Create a release (unpackaged, self-contained: no .NET or Windows App Runtime install needed):

1. Bump the version in both `SitecoreContentTransfer.csproj` (`<Version>`) and `Package.appxmanifest` (`Identity Version`).
2. Publish:

```
dotnet publish .\SitecoreContentTransfer.csproj -c Release -p:Platform=x64 -r win-x64 --self-contained true -p:WindowsPackageType=None -p:WindowsAppSDKSelfContained=true -p:DebugSymbols=false -p:DebugType=None -p:PublishDir=bin/release-win-x64/
```

3. Zip the folder `.\bin\release-win-x64` as `Sitecore-Content-Transfer-GUI-win-x64.zip`.

Notes:
- `WindowsPackageType=None` is required. Without it the exe is built as a packaged (MSIX) app
  (`resources.pri` instead of `SitecoreContentTransfer.pri`) and crashes silently on start with
  REGDB_E_CLASSNOTREG when run from a folder.
- `Assets\App Icon.ico` has a file date in the year 2185, which cannot be stored in a zip.
  Fix once with: `(Get-Item "Assets\App Icon.ico").LastWriteTime = Get-Date`
