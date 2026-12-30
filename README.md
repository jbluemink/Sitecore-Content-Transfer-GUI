# Sitecore Content Transfer GUI

A .NET/C# Windows executable for SitecoreAI

It is built for developers, technical content teams, and administrators who need a fast way to transfer content without hassle, and to set up and explore the Sitecore AI Content Transfer API and Item Transfer API.

This tool uses the Content Transfer API without environment limitations, supports local Docker containers, and enables transfers between different organizations.

See [Using the Sitecore Content Transfer API Locally with Docker](https://stockpick.nl/sitecoreai/sitecore-content-transfer-api-locally-with-docker/) for how to fix local SitecoreAI for Content Transfer API

## Install

1. Download `SitecoreContentTransfer.exe` from the [latest release](https://github.com/jbluemink/Sitecore-Content-Transfer-GUI/releases/latest).
2. Start it. There is nothing to unpack.

You need Windows 10 or 11 (x64) and the .NET 10 Desktop Runtime. If the runtime is missing, the app shows a download link when you start it. You can also install it yourself:

```
winget install Microsoft.DotNet.DesktopRuntime.10
```

The exe is not signed, so Windows SmartScreen can show a warning the first time.

## Security note

This is a development tool. Please note that API keys/client secrets are currently stored in plain text in the local app configuration.

For safer usage, it is recommended to use `.sitecore/user.json` from the Sitecore CLI, or the **Browser login** connection type. Both use access tokens that are typically valid for only a few hours.

## Connection types

- **Client credentials** – client ID/secret from the SitecoreAI Deploy portal.
- **CLI user.json** – reuse the login of the Sitecore CLI (`dotnet sitecore cloud login`).
- **Browser login** – sign in with your Sitecore Cloud Portal account (OAuth device code flow, same as the Sitecore CLI). A browser opens, you confirm the code shown in the app, and then pick an environment from the list retrieved via the XM Cloud Deploy API. Source and destination are signed in separately, so you can transfer between organizations. Tokens are refreshed automatically and stored in `%AppData%\SitecoreContentTransfer\interactive-user.json` (Sitecore CLI user.json format).

See also: https://github.com/jbluemink/SitecoreCommander

## Local config and presets location

The app stores the last used configuration and presets in:

`%AppData%\SitecoreContentTransfer\transferconfig.json`

If you started an older version as an MSIX package, for example from Visual Studio, its files are in `%LocalAppData%\Packages\<PackageId>\LocalCache\Roaming\SitecoreContentTransfer`. Copy them to the folder above to keep your presets.
