<#
  Makes the Microsoft Store package (MSIX) from a finished "publish" folder.
  See docs/STORE-LISTING.md.

    ./scripts/build-msix.ps1          ChromeProfileBackup-Store-v0.1.5.msix
                                      unsigned, for Partner Centre upload
                                      (Microsoft signs Store packages)
    ./scripts/build-msix.ps1 -Test    ChromeProfileBackup-Store-TEST-v0.1.5.msix
                                      self-signed sideload test package plus
                                      ChromeProfileBackup-Store-TEST.cer

  Sideload test install (own PC only):
    1. Right-click the .cer -> Install Certificate -> Local Machine ->
       "Trusted People" store (admin prompt). Or in admin PowerShell:
       Import-Certificate -FilePath .\ChromeProfileBackup-Store-TEST.cer `
         -CertStoreLocation Cert:\LocalMachine\TrustedPeople
    2. Double-click the TEST .msix, or: Add-AppxPackage .\ChromeProfileBackup-Store-TEST-v0.1.5.msix
    3. Afterwards remove the test certificate and uninstall the test app;
       never distribute the test package/certificate to users.

  Needs the free Windows SDK (makepri.exe, makeappx.exe, signtool.exe).
  Identity: store/identity.json, overridden by the environment variables
  STORE_IDENTITY_NAME, STORE_PUBLISHER, STORE_PUBLISHER_NAME and
  STORE_DISPLAY_NAME (repository variables on GitHub) when they are set.
  DisplayName must match the name reserved in Partner Centre exactly:
  "Profile Backup & Restore Manager for Chrome".
#>
param(
  [string]$Publish = "publish",
  [string]$Out = "dist/store",
  [switch]$Test
)
$ErrorActionPreference = "Stop"
$root = Split-Path $PSScriptRoot -Parent
Set-Location $root

function Find-SdkTool([string]$name) {
  $found = Get-ChildItem "${env:ProgramFiles(x86)}\Windows Kits\10\bin\10.*\x64\$name" -ErrorAction SilentlyContinue |
    Sort-Object { [version]$_.Directory.Parent.Name } | Select-Object -Last 1
  if (-not $found) { throw "$name is missing. Install the Windows SDK (free)." }
  $found.FullName
}

# ---- Version. The Store does not accept packages whose first number is 0,
# and the fourth number belongs to the Store. So the first number is one
# higher: app 0.1.5 -> Store package 1.1.5.0. The app still shows 0.1.5.
$version = ([xml](Get-Content src/ChromeProfileBackup.App/ChromeProfileBackup.App.csproj)).Project.PropertyGroup.Version |
  Where-Object { $_ } | Select-Object -First 1
$version = "$version".Trim()
$parts = [version]$version
if ($parts.Build -lt 0) { throw "The version in ChromeProfileBackup.App.csproj needs three numbers, like 0.1.5" }
$packageVersion = "$($parts.Major + 1).$($parts.Minor).$($parts.Build).0"

# ---- Identity (repository variables first, store/identity.json fallback)
$file = Get-Content store/identity.json -Raw | ConvertFrom-Json
function Pick($variable, $value) { if ($variable) { "$variable".Trim() } else { "$value".Trim() } }
$identity = @{
  IdentityName         = Pick $env:STORE_IDENTITY_NAME $file.IdentityName
  Publisher            = Pick $env:STORE_PUBLISHER $file.Publisher
  PublisherDisplayName = Pick $env:STORE_PUBLISHER_NAME $file.PublisherDisplayName
  DisplayName          = Pick $env:STORE_DISPLAY_NAME $file.DisplayName
  Version              = $packageVersion
}
if ($Test) {
  # Separate identity so the test package never collides with the Store one.
  # Publisher stays a plain CN= so a self-signed cert can match it exactly.
  $identity.IdentityName = "IsaacPC.ProfileBackupRestoreManager.StoreTest"
  $identity.Publisher = "CN=Isaac PC"
  $identity.DisplayName = "Profile Backup & Restore Manager for Chrome (Store test)"
}

# ---- Collect the files
if (-not (Test-Path (Join-Path $Publish "ChromeProfileBackup.exe"))) {
  throw "$Publish/ChromeProfileBackup.exe is missing. Publish the app first."
}
$kind = if ($Test) { "Store-TEST" } else { "Store" }
New-Item $Out -ItemType Directory -Force | Out-Null
$stage = Join-Path $Out "files-$kind"
if (Test-Path $stage) { Remove-Item $stage -Recurse -Force }
New-Item $stage -ItemType Directory | Out-Null

# Logo assets are generated (75 files) instead of committed; see script header.
if (-not (Test-Path store/Assets/Square150x150Logo.png)) {
  python -m pip install --quiet pillow
  python scripts/make-store-logos.py
  if ($LASTEXITCODE -ne 0) { throw "make-store-logos.py failed" }
}
Copy-Item store/Assets $stage -Recurse

$manifest = Get-Content store/AppxManifest.xml -Raw
foreach ($key in $identity.Keys) {
  if (-not $identity[$key]) { throw "The Store identity has no $key" }
  $manifest = $manifest.Replace("{$key}", [System.Security.SecurityElement]::Escape($identity[$key]))
}
$manifestPath = Join-Path (Resolve-Path $stage) "AppxManifest.xml"
[System.IO.File]::WriteAllText($manifestPath, $manifest) # UTF-8 without a mark
$check = [xml](Get-Content $manifestPath -Raw)
if ($check.Package.Identity.OuterXml -match "[{}]" -or $check.Package.Properties.OuterXml -match "[{}]") {
  throw "A placeholder in store/AppxManifest.xml was not filled in"
}

# ---- resources.pri tells Windows which logo to take for which size
$makepri = Find-SdkTool "makepri.exe"
$config = Join-Path (Resolve-Path $Out) "priconfig.xml"
& $makepri createconfig /cf $config /dq en-US /o | Out-Null
if ($LASTEXITCODE -ne 0) { throw "makepri createconfig failed" }
$xml = [xml](Get-Content $config -Raw)
$split = $xml.SelectSingleNode("//packaging") # would split large logos into own files; bundles only
if ($split) { $split.ParentNode.RemoveChild($split) | Out-Null; $xml.Save($config) }
& $makepri new /pr (Resolve-Path $stage) /cf $config /mn $manifestPath /of (Join-Path (Resolve-Path $stage) "resources.pri") /o
if ($LASTEXITCODE -ne 0) { throw "makepri new failed" }

# ---- The program: exactly the files of the normal installer, plus the icon
# the main window loads from beside the exe.
Copy-Item (Join-Path $Publish "*") $stage -Recurse -Exclude "*.pdb"
Copy-Item assets/app.ico (Join-Path $stage "app.ico") -Force

# ---- Pack. makeappx also checks the manifest.
$package = Join-Path (Resolve-Path $Out) "ChromeProfileBackup-$kind-v$version.msix"
& (Find-SdkTool "makeappx.exe") pack /o /h SHA256 /d (Resolve-Path $stage) /p $package
if ($LASTEXITCODE -ne 0) { throw "makeappx failed" }

if ($Test) {
  # Self-sign so the package can be sideloaded on the owner's own PC.
  # The certificate subject must match the manifest Publisher exactly.
  $cert = New-SelfSignedCertificate -Type Custom -Subject $identity.Publisher `
    -KeyUsage DigitalSignature -FriendlyName "ChromeProfileBackup Store TEST (self-signed)" `
    -CertStoreLocation "Cert:\CurrentUser\My" `
    -TextExtension @("2.5.29.37={text}1.3.6.1.5.5.7.3.3", "2.5.29.19={text}")
  $pfx = Join-Path (Resolve-Path $Out) "ChromeProfileBackup-Store-TEST.pfx"
  $password = ConvertTo-SecureString "test-only" -AsPlainText -Force
  Export-PfxCertificate -Cert $cert -FilePath $pfx -Password $password | Out-Null
  $cer = Join-Path (Resolve-Path $Out) "ChromeProfileBackup-Store-TEST.cer"
  Export-Certificate -Cert $cert -FilePath $cer | Out-Null
  & (Find-SdkTool "signtool.exe") sign /fd SHA256 /a /f $pfx /p "test-only" $package
  if ($LASTEXITCODE -ne 0) { throw "signtool failed" }
  Remove-Item $pfx -Force
  Remove-Item "Cert:\CurrentUser\My\$($cert.Thumbprint)" -Force
  "Test certificate: $cer (install into Local Machine 'Trusted People' before sideloading; see script header)"
}

"{0}: {1:N1} MB, package version {2}, name in the Store: {3}" -f `
  (Split-Path $package -Leaf), ((Get-Item $package).Length / 1MB), $packageVersion, $identity.DisplayName
