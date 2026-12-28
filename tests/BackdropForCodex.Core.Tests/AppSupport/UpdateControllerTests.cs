using System.Security.Cryptography;
using BackdropForCodex.App.Services.Preferences;
using BackdropForCodex.App.Services.Updates;
using Xunit;
using static BackdropForCodex.Core.Tests.AppSupport.UpdateTestData;

namespace BackdropForCodex.Core.Tests.AppSupport;

public sealed class UpdateControllerTests : IDisposable
{
    private readonly DirectoryInfo _directory = Directory.CreateTempSubdirectory("backdrop-update-ui-");
    private readonly Clock _clock = new();
    private readonly ECDsa _signer = ECDsa.Create(ECCurve.NamedCurves.nistP256);
    private readonly byte[] _zip = Archive(Exe);
    private string Settings => Path.Combine(_directory.FullName, "update-settings.json");
    private string Host => Path.Combine(_directory.FullName, Exe);
    private static readonly Version Latest = new(1, 10, 0);

    public UpdateControllerTests() => File.WriteAllText(Host, "original");

    private static HttpResponseMessage Release() =>
        Ok("""{"tag_name":"v1.10.0","draft":false,"prerelease":false}"""u8.ToArray());

    private PortableUpdate Install(HttpClient client, int major = 1) =>
        new(Host, new Version(major, 9, 9), new UpdateFeed(
            Convert.ToBase64String(_signer.ExportSubjectPublicKeyInfo()), client));

    [Fact]
    public void ResetWithoutAnInstallerStillRevokesConsentForTheSelectedChannel()
    {
        var stable = AppStoragePaths.Resolve(_directory.FullName, "1.7.0");
        var preview = AppStoragePaths.Resolve(_directory.FullName, "1.7.0-rc.1");
        Directory.CreateDirectory(Path.GetDirectoryName(preview.UpdatePreferences)!);
        File.WriteAllText(stable.UpdatePreferences, """{"Mode":2}""");
        File.WriteAllText(preview.UpdatePreferences, """{"Mode":1}""");

        stable.ClearUpdatePreferences();
        stable.ClearUpdatePreferences();
        Assert.False(File.Exists(stable.UpdatePreferences));
        Assert.True(File.Exists(preview.UpdatePreferences));
    }

    [Fact]
    public async Task FirstRunAndManualModeOnlyContactGitHubOnRequest()
    {
        using var handler = new ReleaseHandler(Release(), Ok(CreateEnvelope(_signer, _zip)), Ok(_zip));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using var updates = new UpdateController(install, Settings);
        Assert.Equal(install.Current, updates.CurrentVersion);
        Assert.False(updates.HasChosenMode);
        await updates.CheckIfDueAsync();
        updates.SetMode(UpdateMode.Manual);
        await updates.CheckIfDueAsync();
        Assert.Empty(handler.Urls);
        Assert.True(updates.HasChosenMode);

        await updates.CheckAsync();
        Assert.Equal(UpdateStatus.Available, updates.Status);
        Assert.Equal(Latest, updates.LatestVersion);
        Assert.Equal(2, handler.Urls.Count);
        await updates.DownloadAsync();
        Assert.Equal(UpdateStatus.Ready, updates.Status);
        Assert.False(File.Exists(install.Pending));
        await updates.ExitAsync(clean: true);
        Assert.True(File.Exists(install.Pending));
        Assert.Equal("original", File.ReadAllText(Host));
    }

    [Fact]
    public async Task NotifyPersistsVerifiedOfferAndChecksAtMostOncePerDayAcrossRestarts()
    {
        var envelope = CreateEnvelope(_signer, _zip);
        using var handler = new ReleaseHandler(Release(), Ok(envelope), Release(), Ok(envelope));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using (var updates = new UpdateController(install, Settings, clock: _clock))
        {
            updates.SetMode(UpdateMode.Notify);
            Assert.Equal(UpdateStatus.Available, updates.Status);
            Assert.Equal(_clock.Now, updates.LastChecked);
        }

        using var restarted = new UpdateController(install, Settings, clock: _clock);
        _clock.Now += TimeSpan.FromHours(23);
        await restarted.CheckIfDueAsync();
        Assert.Equal(UpdateMode.Notify, restarted.Mode);
        Assert.Equal(UpdateStatus.Available, restarted.Status);
        Assert.Equal(Latest, restarted.LatestVersion);
        Assert.Equal(2, handler.Urls.Count);
        _clock.Now += TimeSpan.FromHours(1);
        await restarted.CheckIfDueAsync();
        Assert.Equal(4, handler.Urls.Count);
        Assert.False(File.Exists(install.Candidate(Latest)));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task AutomaticDownloadsOnlyAfterApprovalForMajorOrPreviouslyRejectedVersion(bool major)
    {
        using var handler = new ReleaseHandler(Release(), Ok(CreateEnvelope(_signer, _zip)), Ok(_zip));
        using var client = new HttpClient(handler);
        var install = Install(client, major ? 0 : 1);
        using var updates = new UpdateController(install, Settings, major ? null : Latest, _clock);
        if (!major)
        {
            Assert.Equal(UpdateStatus.RolledBack, updates.Status);
            _clock.Now += TimeSpan.FromDays(1);
        }

        updates.SetMode(UpdateMode.Automatic);
        Assert.Equal(UpdateStatus.Available, updates.Status);
        Assert.Equal(2, handler.Urls.Count);
        await updates.DownloadAsync();
        Assert.Equal(UpdateStatus.Ready, updates.Status);
        await updates.ExitAsync(clean: false);
        Assert.False(File.Exists(install.Pending));
    }

    [Fact]
    public async Task AutomaticStagesInBackgroundAndResetCancelsInstallationAndNetworkConsent()
    {
        using var handler = new ReleaseHandler(Release(), Ok(CreateEnvelope(_signer, _zip)), Ok(_zip));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using var updates = new UpdateController(install, Settings, clock: _clock);
        var ready = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        updates.Changed += (_, _) =>
        {
            if (updates.Status == UpdateStatus.Ready)
            {
                ready.TrySetResult();
            }
        };
        updates.SetMode(UpdateMode.Automatic);
        await ready.Task.WaitAsync(TimeSpan.FromSeconds(10));
        Assert.Equal(3, handler.Urls.Count);
        Assert.True(File.Exists(install.Candidate(Latest)));
        updates.Reset();
        Assert.False(updates.HasChosenMode);
        Assert.Null(updates.LastChecked);
        Assert.False(File.Exists(Settings));
        Assert.False(File.Exists(install.Candidate(Latest)));
        await updates.ExitAsync(true);
        Assert.False(File.Exists(install.Pending));
    }

    [Fact]
    public async Task CancellingReadyUpdateRemovesCandidateAndLeavesOfferForManualDownload()
    {
        using var handler = new ReleaseHandler(Release(), Ok(CreateEnvelope(_signer, _zip)), Ok(_zip));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using var updates = new UpdateController(install, Settings);
        await updates.CheckAsync();
        await updates.DownloadAsync();
        Assert.Equal(UpdateStatus.Ready, updates.Status);
        updates.CancelPending();
        Assert.Equal(UpdateStatus.Available, updates.Status);
        Assert.False(File.Exists(install.Candidate(Latest)));
        await updates.ExitAsync(clean: true);
        Assert.False(File.Exists(install.Pending));
    }

    [Fact]
    public async Task FailedPromotionStopsChecksAndDistinguishesRunningTrialFromRollback()
    {
        using var handler = new ReleaseHandler();
        using var client = new HttpClient(handler);
        var install = Install(client);
        using var updates = new UpdateController(install, Settings);
        var failed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        updates.Changed += (_, _) =>
        {
            if (updates.Status == UpdateStatus.InstallFailed)
            {
                failed.TrySetResult();
            }
        };
        updates.Start(trial: true);
        await failed.Task.WaitAsync(TimeSpan.FromSeconds(5));
        updates.SetMode(UpdateMode.Automatic);
        await updates.CheckAsync();
        Assert.Empty(handler.Urls);
        Assert.Equal(UpdateStatus.InstallFailed, updates.Status);
        Assert.Equal("original", File.ReadAllText(Host));
    }

    [Fact]
    public async Task SwitchingToManualCancelsInFlightRequestWithoutLateNotification()
    {
        using var handler = new SlowHandler();
        using var client = new HttpClient(handler);
        using var updates = new UpdateController(Install(client), Settings);
        updates.SetMode(UpdateMode.Notify);
        updates.SetMode(UpdateMode.Manual);
        await handler.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
        Assert.Equal(UpdateMode.Manual, updates.Mode);
        Assert.Equal(UpdateStatus.Idle, updates.Status);
        Assert.Null(updates.LatestVersion);
    }

    [Theory]
    [InlineData("""{"Mode":999}""")]
    [InlineData("""{"Mode":0,"Mode":2}""")]
    [InlineData("""{"Mode":2,"UnsupportedSetting":1}""")]
    public async Task InvalidPreferencesNeverOptUserIntoNetworking(string invalid)
    {
        File.WriteAllText(Settings, invalid);
        using var handler = new ReleaseHandler();
        using var client = new HttpClient(handler);
        using var updates = new UpdateController(Install(client), Settings);
        await updates.CheckIfDueAsync();
        Assert.False(updates.HasChosenMode);
        Assert.Equal(UpdateStatus.Failed, updates.Status);
        Assert.Empty(handler.Urls);
    }

    [Fact]
    public async Task CancellingAnActiveDownloadWaitsForCleanupAndNeverPublishesAPartialUpdate()
    {
        using var handler = new SlowDownloadHandler(CreateEnvelope(_signer, _zip));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using var updates = new UpdateController(install, Settings);
        await updates.CheckAsync();
        var download = updates.DownloadAsync();
        try
        {
            await handler.Started.Task.WaitAsync(TimeSpan.FromSeconds(5));
            Assert.Equal(UpdateStatus.Downloading, updates.Status);
            updates.CancelPending();
            Assert.Equal(UpdateStatus.Available, updates.Status);
            await handler.Cancelled.Task.WaitAsync(TimeSpan.FromSeconds(5));
            var exit = updates.ExitAsync(clean: true);
            Assert.False(exit.IsCompleted);
            handler.AllowCleanup.TrySetResult();
            await Task.WhenAll(download, exit).WaitAsync(TimeSpan.FromSeconds(5));
            Assert.False(File.Exists(install.Candidate(Latest)));
            Assert.False(File.Exists(install.Pending));
            Assert.Equal("original", File.ReadAllText(Host));
        }
        finally
        {
            handler.AllowCleanup.TrySetResult();
            updates.Dispose();
            await download;
        }
    }

    [Fact]
    public async Task CancelledVersionStaysManualAfterRestartAndNextDailyCheck()
    {
        var envelope = CreateEnvelope(_signer, _zip);
        using var handler = new ReleaseHandler(Release(), Ok(envelope), Ok(_zip), Release(), Ok(envelope), Ok(_zip));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using (var updates = new UpdateController(install, Settings, clock: _clock))
        {
            await updates.CheckAsync();
            await updates.DownloadAsync();
            updates.SetMode(UpdateMode.Automatic);
            updates.CancelPending();
            await updates.ExitAsync(clean: true);
        }

        _clock.Now += TimeSpan.FromDays(1);
        using var restarted = new UpdateController(install, Settings, clock: _clock);
        await restarted.CheckIfDueAsync();
        Assert.Equal(UpdateMode.Automatic, restarted.Mode);
        Assert.Equal(UpdateStatus.Available, restarted.Status);
        Assert.Equal(5, handler.Urls.Count);
        Assert.False(File.Exists(install.Candidate(Latest)));
        await restarted.DownloadAsync();
        Assert.Equal(UpdateStatus.Ready, restarted.Status);
        await restarted.ExitAsync(clean: false);
        Assert.False(File.Exists(install.Candidate(Latest)));
        Assert.False(File.Exists(install.Pending));
    }

    [Fact]
    public async Task FailingToSaveAModeCannotDisableCancellationOfTheReadyUpdate()
    {
        using var handler = new ReleaseHandler(Release(), Ok(CreateEnvelope(_signer, _zip)), Ok(_zip));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using var updates = new UpdateController(install, Settings);
        await updates.CheckAsync();
        await updates.DownloadAsync();
        using (File.OpenRead(Settings))
        {
            updates.SetMode(UpdateMode.Notify);
            Assert.Equal(UpdateStatus.ReadOnly, updates.Status);
        }

        updates.CancelPending();
        await updates.ExitAsync(true);
        Assert.False(File.Exists(install.Candidate(Latest)));
        Assert.False(File.Exists(install.Pending));
    }

    [Fact]
    public async Task RollbackRemainsInForceWhenSavingTheRejectionInitiallyFails()
    {
        using var handler = new ReleaseHandler(Release(), Ok(CreateEnvelope(_signer, _zip)), Ok(_zip));
        using var client = new HttpClient(handler);
        var install = Install(client);
        File.WriteAllText(Settings, """{"Mode":2}""");
        UpdateController rejected;
        using (File.OpenRead(Settings))
        {
            rejected = new UpdateController(install, Settings, Latest, _clock);
        }

        using (rejected)
        {
            Assert.Equal(UpdateStatus.RolledBack, rejected.Status);
            await rejected.CheckIfDueAsync();
            Assert.Empty(handler.Urls);
            await rejected.ExitAsync(clean: true);
        }

        _clock.Now += TimeSpan.FromDays(1);
        using var restarted = new UpdateController(install, Settings, clock: _clock);
        await restarted.CheckIfDueAsync();
        Assert.Equal(UpdateMode.Automatic, restarted.Mode);
        Assert.Equal(UpdateStatus.Available, restarted.Status);
        Assert.Equal(2, handler.Urls.Count);
        Assert.False(File.Exists(install.Candidate(Latest)));
    }

    [Fact]
    public async Task SelectingAutomaticRefreshesAnExpiredOfferBeforeDownloading()
    {
        using var handler = new ReleaseHandler(Release(), Ok(CreateEnvelope(_signer, _zip)),
            Ok("""{"tag_name":"v1.9.9","draft":false,"prerelease":false}"""u8.ToArray()));
        using var client = new HttpClient(handler);
        var install = Install(client);
        using var updates = new UpdateController(install, Settings, clock: _clock);
        await updates.CheckAsync();
        Assert.Equal(UpdateStatus.Available, updates.Status);
        _clock.Now += TimeSpan.FromDays(15);
        updates.SetMode(UpdateMode.Automatic);
        Assert.Equal(UpdateStatus.Current, updates.Status);
        Assert.Null(updates.LatestVersion);
        Assert.Equal(handler.Urls[0], handler.Urls[2]);
    }

    private sealed class SlowDownloadHandler(byte[] envelope) : HttpMessageHandler
    {
        internal TaskCompletionSource Started { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        internal TaskCompletionSource AllowCleanup { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path.EndsWith("/latest", StringComparison.Ordinal))
            {
                return Release();
            }

            if (path.EndsWith(".json", StringComparison.Ordinal))
            {
                return Ok(envelope);
            }

            using var cancellation = cancellationToken.Register(() => Cancelled.TrySetResult());
            Started.TrySetResult();
            // Simulate a response stream that takes a moment to release its handle after cancellation.
            await AllowCleanup.Task.WaitAsync(TimeSpan.FromSeconds(10), CancellationToken.None);
            cancellationToken.ThrowIfCancellationRequested();
            throw new InvalidOperationException("The cancelled download should not complete.");
        }
    }

    private sealed class SlowHandler : HttpMessageHandler
    {
        internal TaskCompletionSource Cancelled { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken)
        {
            try
            {
                await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                Cancelled.TrySetResult();
                throw;
            }
            throw new InvalidOperationException();
        }
    }

    private sealed class Clock : TimeProvider
    {
        internal DateTimeOffset Now { get; set; } = DateTimeOffset.UnixEpoch;
        public override DateTimeOffset GetUtcNow() => Now;
    }

    public void Dispose()
    {
        _signer.Dispose();
        _directory.Delete(recursive: true);
    }
}
