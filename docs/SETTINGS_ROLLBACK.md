# Roll back to Backdrop for Codex v1.6.1

The installed release keeps its wallpaper settings in `%LOCALAPPDATA%\CodexWallpaper\settings.json`. Local previews and release candidates use the `Preview` subfolder.

Before v1.7.0 changes settings that v1.6.1 can read, it writes a read-only, byte-for-byte copy to `settings.v1.6.1.backup.json` in the same folder. Later saves keep that first copy. Opening the app or saving identical bytes leaves the settings file unchanged. If the active settings already contain v1.7 fields, an older copy is available only if it was preserved earlier.

## Restore the old settings

1. Exit both versions of Backdrop from the tray. In File Explorer, open `%LOCALAPPDATA%\CodexWallpaper` and enable file name extensions.
2. Rename the current `settings.json` to an unused name such as `settings-v1.7-saved.json`. This keeps the v1.7 settings for a later upgrade.
3. Copy `settings.v1.6.1.backup.json` to `settings.json` in the same folder. Keep the original backup. Open **Properties** on the new `settings.json` and clear **Read-only** so v1.6.1 can save changes.
4. Start v1.6.1. To return to v1.7, exit Backdrop, move the settings last used by v1.6.1 to a separate name, and put the saved v1.7 file back as `settings.json`.

An older settings copy you saved separately can be used in step 3. To start v1.6.1 with defaults, keep the current settings under the separate name and leave `settings.json` absent. Both versions use the original media file paths. A `.backdrop` file contains profiles that can be imported into a compatible version under the same Windows account. v1.6.1 rejects settings containing `appearance` or `automaticReadability` and profile exports containing `appearance`.

UI preferences remain in `ui-settings.json`. Switching, transitions, and updater preferences have their own files. The updater’s startup recovery restores the executable. For settings recovery, use the steps above.

If saving reports a backup problem, close other Backdrop instances and check that the settings folder is writable and has free space. If a conflicting file or folder occupies `settings.v1.6.1.backup.json`, move it to a different name for safekeeping, then retry. **Reset app** clears the managed backup together with the active settings and migration backups. Copy any settings you want to keep to a separate folder before resetting.

# 回退到 Backdrop for Codex v1.6.1

正式版的壁纸配置位于 `%LOCALAPPDATA%\CodexWallpaper\settings.json`。本地预览版和候选版使用 `Preview` 子目录。

v1.7.0 首次改写 v1.6.1 能读取的配置前，会在同目录逐字节复制原文件，保存为只读的 `settings.v1.6.1.backup.json`。后续保存保留这份最初的备份。只是打开应用或保存完全相同的内容时，文件保持原样。如果当前配置已包含新版字段，需要使用之前保留的旧版配置。

## 还原旧版配置

1. 从托盘完全退出两个版本的 Backdrop。在资源管理器中打开 `%LOCALAPPDATA%\CodexWallpaper`，并打开文件扩展名显示。
2. 把当前 `settings.json` 改成一个未被占用的文件名，例如 `settings-v1.7-saved.json`，留待以后升级时使用。
3. 将 `settings.v1.6.1.backup.json` 复制一份，同目录命名为 `settings.json`。原备份留在原处。在新 `settings.json` 的属性里取消勾选**只读**，让 v1.6.1 能保存设置。
4. 启动 v1.6.1。以后回到 v1.7 时，先完全退出 Backdrop，把 v1.6.1 用过的配置另存，再把留存的 v1.7 文件放回并命名为 `settings.json`。

第 3 步也可使用自行保留的旧版配置。如果希望用默认设置启动 v1.6.1，完成第 2 步即可。两个版本都使用配置里的原始媒体路径。`.backdrop` 用于在同一 Windows 账户下向兼容版本导入方案。v1.6.1 会拒绝含 `appearance` 或 `automaticReadability` 的配置，以及含 `appearance` 的方案导出文件。

窗口和界面偏好仍保存在 `ui-settings.json`，壁纸切换、过渡和更新偏好各自保存。更新器的启动恢复只回退主程序，配置要按上面的步骤还原。

如果保存时提示备份失败，先退出其他 Backdrop 实例，并检查设置目录的访问权限和可用空间。若已有同名文件或文件夹造成冲突，请先把它移到别处留存，再重试保存。**重置应用**会清除当前配置、迁移备份和应用管理的回退备份。重置前，请将仍需保留的配置复制到其他目录。
