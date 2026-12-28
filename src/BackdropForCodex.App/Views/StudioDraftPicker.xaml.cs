using System.IO;
using System.Windows;
using System.Windows.Controls;
using BackdropForCodex.App.Services.Localization;
using BackdropForCodex.App.Services.Studio;

namespace BackdropForCodex.App.Views;

internal partial class StudioDraftPicker : UserControl
{
    private readonly StudioDraft _draft;

    internal StudioDraftPicker(StudioDraft draft, IAppTextProvider text)
    {
        InitializeComponent();
        _draft = draft;
        string Label(StudioDraftEdit edit) => edit.Current.SourcePath is { } source
            ? Path.GetFileName(source)
            : text.GetString($"Studio_Pattern_{edit.Current.Recipe.Pattern}");
        string NameFor(StudioDraft session) => session.Other is { } other
            ? $"{Label(session.Active)} · {Label(other)}"
            : Label(session.Active);

        if (draft.Deferred is { } earlier)
        {
            SingleDraft.Visibility = Visibility.Collapsed;
            Drafts.Visibility = Visibility.Visible;
            Drafts.ItemsSource = new[] { NameFor(draft), NameFor(earlier) };
            Drafts.SelectedIndex = 0;
        }
        else
        {
            DraftName.Text = NameFor(draft);
            DraftName.ToolTip = DraftName.Text;
        }
    }

    internal StudioDraft Selected => Drafts.SelectedIndex == 1 && _draft.Deferred is { } earlier
        ? earlier with { Deferred = _draft with { Deferred = null } }
        : _draft;
}
