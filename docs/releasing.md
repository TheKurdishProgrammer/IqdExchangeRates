# Release IqdExchangeRates

Run these steps in PowerShell from the IqdExchangeRates repository root. Use a .NET SDK that supports .NET 8, Git, and a GitHub account with write access. For a GitHub release page, install GitHub CLI and sign in with `gh auth login`.

## 1. Set the version and test

Check `git status --short --branch` and review the changes planned for this release. Choose a version that has never been uploaded to NuGet.org for this package ID. Use a patch for compatible fixes, a minor version for compatible features, and a major version for breaking changes. `1.1.1` below is an example.

Set `<Version>1.1.1</Version>` in [IqdExchangeRates.csproj](../src/IqdExchangeRates/IqdExchangeRates.csproj). If releasing a companion package as well, set its version and make sure its dependency resolves to the intended core version. Verify both package IDs on NuGet.org before publishing.

```powershell
dotnet test -c Release
git diff --check
git status --short
```

Review and stage the files for the release, then commit them. Pack from that commit so NuGet's repository metadata points to the source you ship.

## 2. Build the NuGet package and push the source

```powershell
$releaseVersion = '1.1.1'
$releaseTag = "v$releaseVersion"
$releasePackage = "artifacts/IqdExchangeRates.$releaseVersion.nupkg"

dotnet pack src/IqdExchangeRates/IqdExchangeRates.csproj -c Release -o artifacts
Get-Item -LiteralPath $releasePackage
git status --short --branch
```

Check the package README, license, version, and dependencies before uploading. Open the `.nupkg` as a ZIP archive to review its contents. If you pack a companion package, review its `.nuspec` dependency on the core package.

Push the reviewed commit to `main`. If using a pull request, merge it through GitHub, then pull and pack from the resulting `main` commit before tagging.

```powershell
git push origin main
git tag -a $releaseTag -m "IqdExchangeRates $releaseVersion"
git push origin "refs/tags/$releaseTag"
```

Run each step only after the previous command succeeds.

## 3. Publish to NuGet.org

Create a short-lived [NuGet API key](https://www.nuget.org/account/apikeys) scoped to the package IDs you are releasing. Use the push scope for new versions, or the scope that also allows new packages when publishing a new ID. Paste the key only at the masked prompt.

```powershell
$releaseKey = Read-Host 'NuGet API key' -AsSecureString
try {
    $env:NUGET_API_KEY = [System.Net.NetworkCredential]::new('', $releaseKey).Password
    dotnet nuget push $releasePackage --source https://api.nuget.org/v3/index.json --no-symbols
    if ($LASTEXITCODE -ne 0) { throw 'NuGet push failed.' }
}
finally {
    Remove-Item Env:NUGET_API_KEY -ErrorAction SilentlyContinue
    $releaseKey.Dispose()
}
```

If releasing a companion package, publish its exact artifact after the core upload succeeds. If NuGet reports a duplicate version, check the existing listing before proceeding. A changed package needs a new version.

Check the version page on NuGet.org after validation and indexing. Verify a restore from the public feed in a clean temporary project.

```powershell
$checkDir = Join-Path $env:TEMP ("IqdReleaseCheck-" + [Guid]::NewGuid())
dotnet new classlib --framework net8.0 --output $checkDir
Push-Location $checkDir
try {
    dotnet add package IqdExchangeRates --version $releaseVersion --source https://api.nuget.org/v3/index.json
    if ($LASTEXITCODE -ne 0) { throw 'Public NuGet restore failed.' }
    dotnet build --no-restore
}
finally {
    Pop-Location
}
```

For a companion release, also restore that package in the test project and confirm it resolves the intended core version.

## 4. Create the GitHub release

After NuGet installation succeeds, create the release from the pushed tag. Review the generated notes and include any known limitations. NuGet.org hosts the installable package, so attaching the same file to GitHub is optional.

```powershell
gh release create $releaseTag --verify-tag --title "IqdExchangeRates $releaseVersion" --generate-notes
gh release view $releaseTag --json url,tagName
```

[NuGet publishing guide](https://learn.microsoft.com/en-us/nuget/nuget-org/publish-a-package) · [GitHub CLI release guide](https://cli.github.com/manual/gh_release_create)
