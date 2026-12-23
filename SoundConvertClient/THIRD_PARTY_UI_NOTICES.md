# UI source attribution

The V0.14.5 desktop title bar and application themes follow the local
CommunicationTool window design. The following packages supply the control themes and widgets.

- Semi.Avalonia 12.1.0.2, MIT, `App/Notices/Semi.Avalonia-MIT.txt`
- Irihi.Ursa and Irihi.Ursa.Themes.Semi 2.3.2, MIT, `App/Notices/Ursa-MIT.txt`
- Irihi.Avalonia.Shared and Irihi.Avalonia.Shared.Contracts 0.5.0, MIT, `App/Notices/Irihi.Avalonia.Shared-MIT.txt`

The application shell, navigation dimensions, Fluent icon font treatment, color tokens, card/button/text styles and overview step layout are adapted from:

- Controller Forwarding Tool — https://github.com/XingYu-999/ControllerForwardingTool
- Source inspected locally: `D:\GithubClone\ControllerForwardingTool\ControllerForwardingTool\Views\MainWindow.axaml`, `Views\OverviewPage.axaml`, `Views\SettingsPage.axaml`, and `App.axaml`.
- Copyright (c) 2026 Controller Forwarding Tool contributors.
- Licensed under MIT. The full notice is included in `App/Notices/ControllerForwardingTool-MIT.txt` and copied to the application output.

Segoe Fluent Icons / Segoe MDL2 Assets are Windows system icon fonts, referenced by font family; no font binaries are redistributed. Navigation chevron paths are reused from the reference shell.

This reuse is visual/application-shell code only. Controller protocol, controller artwork, vendor identity, and unrelated functionality are not presented as USB Audio Bridge functionality.
