# Install SoundCharts for ArcGIS

Install a released build of SoundCharts for ArcGIS into ArcGIS Pro for the
current Windows user. To build and install it from source instead, see
[CONTRIBUTING.md](https://github.com/philliphoff/EncDotNet.ArcGIS/blob/main/CONTRIBUTING.md).

## Prerequisites

- ArcGIS Pro 3.7 or later, on Windows.

## Download a release

Each release on the
[releases page](https://github.com/philliphoff/EncDotNet.ArcGIS/releases)
has two packages, and a `SoundCharts-for-ArcGIS-<version>.zip` with both:

| File | What it is |
|---|---|
| `EncDotNet.ArcGIS.SoundCharts.esriAddinX` | The add-in: the **SoundCharts** tab, its panes, SoundCharts Tools and `s100` |
| `EncDotNet.ArcGIS.SoundCharts.Features.esriPlugin` | A plugin datasource that **Add as Feature Layers** reads datasets through |

Download both packages, or the `.zip` and extract it.

## Install the packages

1. Close ArcGIS Pro. Pro reads add-ins when it starts.
2. Double-click `EncDotNet.ArcGIS.SoundCharts.esriAddinX`, and choose
   **Install Add-In** in the ArcGIS Add-In Installation Utility.
3. Double-click `EncDotNet.ArcGIS.SoundCharts.Features.esriPlugin`, and
   install it the same way.
4. Start ArcGIS Pro and open a project.

The **SoundCharts** tab is on the ribbon. To check the installed version,
choose **About SoundCharts** on the **SoundCharts** tab.

> [!NOTE]
> The packages are signed with a self-signed certificate, so Pro shows their
> signature as untrusted. If Pro is set to load only add-ins signed by a
> trusted publisher, it doesn't load SoundCharts unless you
> [trust the signing certificate](#trust-the-signing-certificate).

### Install with PowerShell

From a clone of the repository,
[`tools/deploy-addin.ps1`](https://github.com/philliphoff/EncDotNet.ArcGIS/blob/main/tools/deploy-addin.ps1)
copies both packages to Pro's per-user add-in folders, where the
installation utility puts them:

```powershell
tools/deploy-addin.ps1 -Path path\to\EncDotNet.ArcGIS.SoundCharts.esriAddinX -PluginPath path\to\EncDotNet.ArcGIS.SoundCharts.Features.esriPlugin
```

## Trust the signing certificate

Each release is signed with the project's self-signed code-signing
certificate, and has its public certificate, `SoundCharts.cer`, as a release
asset and in the `.zip`. The certificate's subject is
`CN=SoundCharts for ArcGIS (self-signed)`, and it's valid until 30 November
2041. The same certificate is in the repository at
[`tools/signing/SoundCharts.cer`](https://github.com/philliphoff/EncDotNet.ArcGIS/blob/main/tools/signing/SoundCharts.cer).

The signature shows that the packages haven't changed since the release was
built: Pro shows a changed package's signature as invalid. Because no
certificate authority issued the certificate, Pro shows the signature as
untrusted. That only matters when Pro's add-in security option is
**Require add-ins to be digitally signed by a trusted publisher**.

To have Pro trust the signature, add the certificate to your trusted root
certificates:

1. Check the release's `SoundCharts.cer`. This prints its thumbprint, which
   must be `B57AD2204444FF8921480DB2EF5DA9965E0E8B88`:

   ```powershell
   (Get-PfxCertificate path\to\SoundCharts.cer).Thumbprint
   ```

2. Add it to the current user's trusted root certificates, and accept the
   Windows security warning:

   ```powershell
   Import-Certificate -FilePath path\to\SoundCharts.cer -CertStoreLocation Cert:\CurrentUser\Root
   ```

   To trust it for every user on the computer, run PowerShell as an
   administrator and use `Cert:\LocalMachine\Root` instead.

3. Restart Pro.

> [!WARNING]
> A trusted root certificate lets whoever holds its private key sign code
> that Windows and Pro treat as trusted. The certificate is limited to code
> signing. Only add it if you trust this project's release process, which
> keeps the key in the repository's GitHub Actions secrets.

To stop trusting the certificate, remove it:

```powershell
Get-ChildItem Cert:\CurrentUser\Root | Where-Object Subject -eq 'CN=SoundCharts for ArcGIS (self-signed)' | Remove-Item
```

## Update or remove the add-in

To update, close Pro and install the new release's packages. They replace
the installed ones.

To remove both packages, run this from a clone of the repository, with Pro
closed:

```powershell
tools/deploy-addin.ps1 -Remove
```
