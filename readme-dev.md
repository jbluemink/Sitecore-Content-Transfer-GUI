# Development

You need Windows and the .NET 10 SDK.

```
dotnet run --project SitecoreContentTransfer.csproj
dotnet test SitecoreContentTransfer.slnx
```

## Create a release

Push a version tag:

```
git tag v1.1.0
git push origin v1.1.0
```

The workflow `.github/workflows/release.yml` then runs the tests, builds `SitecoreContentTransfer.exe` with the version number of the tag, and adds it to the GitHub release of that tag. If there is no release yet, the workflow creates one with generated notes, which you can edit afterwards.

You can also create the release on the GitHub website and let GitHub create the tag. The workflow then adds the exe to that release after a few minutes.

You do not have to change `<Version>` in `SitecoreContentTransfer.csproj` for a release; that number is only used for local builds.

## Build the release exe locally

```
dotnet publish SitecoreContentTransfer.csproj -c Release
```

The result is one file: `bin\Release\net10.0-windows\win-x64\publish\SitecoreContentTransfer.exe`. It needs the .NET 10 Desktop Runtime.
