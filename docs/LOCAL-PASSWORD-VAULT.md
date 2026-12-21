# Local password vault (Windows)

Lino's **Settings → Passwords → Open local password vault** is an opt-in local import and manual-reveal tool for the currently selected normal Space. It is independent of WebView2's native password-saving and autofill settings. No browser credential databases are scanned or opened.

- Choose a local UTF-8 browser-export CSV with URL, username and password columns. The importer accepts quoted CSV fields and normalizes each HTTP(S) address to its origin (login paths, queries and fragments are discarded). Other schemes and malformed/oversized records are rejected. Review the count and explicitly confirm before importing; existing origin/username duplicates are skipped, never replaced.
- The selected source CSV is not deleted, modified or copied. A browser-exported CSV may contain plaintext passwords; handle it carefully yourself.
- Select a row and explicitly confirm to reveal or delete that record. Revealed passwords are displayed in a separate window that clears its text when closed. No automatic clipboard write, page filling, credential export, sync or independent passkey provider is included. Native saved passwords are managed separately.
- The vault stores DPAPI-protected metadata and passwords (including website and username) as ciphertext in an additive SQLite table with a foreign key to the Space. Encryption uses [Windows DPAPI CurrentUser](https://learn.microsoft.com/windows/win32/api/dpapi/nf-dpapi-cryptprotectdata), with entropy tied to the exact Space, entry, and data purpose. The encrypted record is not portable to another Windows account or machine in the normal case; no application-level biometric/PIN reauthentication is claimed. Same-user malware, screen capture, and live process memory are outside this protection boundary.
- A normal Space switch does not share entries. Duplicating a Space does not copy vault entries. Private and managed held windows have no local vault entry point. Durable deletion of a Space cascades its protected entries in the same SQLite transaction; deletion is not forensic erasure from all backups or disk remnants.
- The vault's table is additive: the existing v2 profile schema version remains unchanged. A supported older port can ignore the table without rewriting it.

## Hosted verification

The targeted Windows fixture uses only synthetic credentials and a temporary profile/file. It checks UTF-8 CSV boundaries, real DPAPI protection, wrong-scope/purpose and tamper rejection, transactional imports, no literal metadata/secret in SQLite files, app-profile restore, explicit deletion and Space cascade. It also opens the real WPF vault window, uses a fixed synthetic file-picker result, and exercises cancellation, default-deny native confirmation, reveal close-clearing, and a real Space switch.

Run only on a disposable interactive GitHub-hosted Windows desktop:
`dotnet run -c Release --project tests/Lino.Engine.WindowsSmoke -- --local-password-vault`.

This is not a full native password-manager replacement or a hardware-backed passkey test.
