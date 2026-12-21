# WebAuthn and Windows passkeys: verified boundary

The production Lino renderer uses the installed Microsoft Edge WebView2 runtime
and does not install a passkey provider, intercept credential requests, modify
platform authenticator state, or extract private keys. The separate local
password vault contains DPAPI-protected username/password records, not FIDO
keys.

## Synthetic interoperability evidence

The isolated optional [Windows WebAuthn fixture](../../tests/Lino.WebAuthn.WindowsSmoke/Program.cs)
passed [GitHub-hosted Windows run 50719121303 / job 156507033009](https://github.com/WEP-56/Lino-Windows/actions/runs/50719121303/job/156507033009).
It opens the actual Lino WebView2 renderer in a disposable profile and maps one
owned synthetic HTTPS origin to local HTML. After verifying the secure-context
API, it explicitly installs a DevTools **virtual** CTAP2 authenticator (only
inside this hosted test). Registration and discoverable-credential assertion
verify the challenge, origin, RP hash, UP and UV flags, returned user ID and
ES256 signature using the public key. No credential/private-key listing or
export is called; the virtual authenticator is removed. Neither real accounts
nor Windows Hello are used. An unsupported secure-context API or virtual
authenticator exits 78 rather than claiming success.

## Native provider and remaining parity

Microsoft documents WebView2 support for Windows Hello/FIDO-key authentication
in its [MSAL WebView2 documentation](https://learn.microsoft.com/en-us/entra/msal/dotnet/advanced/webview2).
Windows 11 users manage platform passkeys under Settings > Accounts > Passkeys;
the [Windows passkeys documentation](https://learn.microsoft.com/en-us/windows/security/identity-protection/passkeys/)
describes system-managed credentials and Windows Hello verification.

A virtual device test does **not** prove that a physical security key, Hello PIN,
biometric verification, phone-based cross-device credential or third-party
identity provider works in this particular embedded browser. Those require
explicit native/hardware acceptance on a suitable device. The standard Windows
passkey store is also not a separate Lino Space password vault. The Windows
11 24H2 [WebAuthn plugin authenticator interface](https://learn.microsoft.com/en-us/windows/security/identity-protection/hello-for-business/webauthn-apis)
can register a real OS-wide passkey provider, but implementing one would require
a dedicated credential-provider architecture, user verification and an auditable
security design. It is not a WebView2 setting and is not implemented by Lino.
The [DevTools WebAuthn domain](https://chromedevtools.github.io/devtools-protocol/tot/WebAuthn/)
is for testing, never a production provider or verification bypass.

Manual website WebAuthn remains delegated to the native browser/OS. No claim is
made that Windows implements the upstream independent passkey manager or that
system passkeys are isolated by Lino Space.
