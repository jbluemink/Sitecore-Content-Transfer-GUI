# Sitecore Content Transfer GUI

A .NET/C# Windows executable for SitecoreAI

It is built for developers, technical content teams, and administrators who need a fast way to transfer content without hassle, and to set up and explore the Sitecore AI Content Transfer API and Item Transfer API.

This tool uses the Content Transfer API without environment limitations, supports local Docker containers, and enables transfers between different organizations.

See [Using the Sitecore Content Transfer API Locally with Docker](https://stockpick.nl/sitecoreai/sitecore-content-transfer-api-locally-with-docker/) for how to fix local SitecoreAI for Content Transfer API

## Security note

This is a development tool. Please note that API keys/client secrets are currently stored in plain text in the local app configuration.

For safer usage, it is recommended to use `.sitecore/user.json` from the Sitecore CLI, or the **Interactive login (browser)** connection type. Both use access tokens that are typically valid for only a few hours.

## Connection types

- **Client Credentials** – client ID/secret from the SitecoreAI Deploy portal.
- **CLI user.json** – reuse the login of the Sitecore CLI (`dotnet sitecore cloud login`).
- **Interactive login (browser)** – sign in with your Sitecore Cloud Portal account (OAuth device code flow, same as the Sitecore CLI). A browser opens, you confirm the code shown in the app, and then pick an environment from the list retrieved via the XM Cloud Deploy API. Source and destination are signed in separately, so you can transfer between organizations. Tokens are refreshed automatically and stored in `%AppData%\SitecoreContentTransfer\interactive-user.json` (Sitecore CLI user.json format).

See also: https://github.com/jbluemink/SitecoreCommander

## Local config and presets location

The app stores the last used configuration and presets in `transferconfig.json`.

### Unpackaged run (Project / EXE)

`%AppData%\SitecoreContentTransfer\transferconfig.json`

Typical path:

`C:\Users\<YourUser>\AppData\Roaming\SitecoreContentTransfer\transferconfig.json`

### Packaged run (MSIX)

`%LocalAppData%\Packages\<PackageId>\LocalCache\Roaming\SitecoreContentTransfer\transferconfig.json`

Example:

`C:\Users\<YourUser>\AppData\Local\Packages\7e3af4e6-d88d-4da3-989b-726a40d59f30_kctd1eyqpbn18\LocalCache\Roaming\SitecoreContentTransfer\transferconfig.json`
