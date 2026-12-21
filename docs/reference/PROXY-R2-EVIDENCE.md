# Proxy R2 evidence (Windows, 2026-12-21)

This documents functionality aligned after the v0.1.12 Preview release. The
tagged Preview remains unchanged. Native tests ran on disposable GitHub-hosted
Windows runners, not a user's browser profile or real service credentials.

| Area | Native evidence | Scope |
| --- | --- | --- |
| SOCKS5 authentication | [actual managed window](https://github.com/WEP-56/Lino-Windows/actions/runs/50713096577/job/156487862281) | Exact synthetic RFC1929 username/password, correct owned marker; rejected credentials produced no CONNECT; temporary window and owned frontend retired. Explicit plaintext-hop acknowledgement, credentials only for this window. |
| VLESS, VMess, Shadowsocks, Trojan, Hysteria2 | [5/5 native protocol matrix at e112db9](https://github.com/WEP-56/Lino-Windows/actions/runs/50714910732) | Actual temporary MainWindow through pinned helper/owned protocol server to exact local marker. Wrong credentials failed without origin contact for all five; TLS wrong server name/untrusted CA negative tests for TLS protocols. Shadowsocks AES-128-GCM exercised natively; other allowlisted AEAD methods are typed configuration options, not individually tested. |
| Protected reusable advanced nodes | [5/5 actual saved-node native matrix at b6d07f4](https://github.com/WEP-56/Lino-Windows/actions/runs/50717241308) | Durable protected VLESS/VMess/Shadowsocks/Trojan/Hysteria2 node selection opened the exact origin; copied ciphertext with changed authority and deleted selected node refused. Wrong authentication and invalid TLS name/CA negative checks remained. |
| Ordinary persistent advanced Space (single node) | [actual enabled V4 canonical proof at 1ad02ee](https://github.com/WEP-56/Lino-Windows/actions/runs/50718719254/job/156505771144) | VLESS positive and wrong authentication with original unnamed Default UDF, cookie/local storage/history retained; modified/deleted exact protected node denied; explicit ordinary recovery after retirement. Real More menu default No/no mutation and explicit Yes saves frozen marker and exits without launching. Other four protocol data paths separately proved in saved temporary windows. |
| One-time and saved HTTPS subscriptions | [native product proof at eae9500](https://github.com/WEP-56/Lino-Windows/actions/runs/50716172035/job/156497744545) | Repository-owned synthetic text at exact checked-out commit, actual DNS/public-IPv4 socket/TLS/HTTP; saved protected source Refresh → explicit Fetch → one sanitized draft node; catalog Cancel wrote nothing and Save added exactly one node, retaining original route/source. Remote labels discarded to prevent leaking provider-supplied arbitrary token text. |
| Official runtime acquisition | [actual hosted downloader at f47f627](https://github.com/WEP-56/Lino-Windows/actions/runs/50715207643/job/156494677589) | Exact official GitHub x64 ZIP, SHA-256, bounded download/redirect policy, atomic publication, verified cache reuse, corrupt file not overwritten, canceled request no file. App does not bundle the executable or automatically run/download it. |

## Active constraints

- Ordinary browser proxy profiles remain HTTP(S)/SOCKS5 endpoints without
  embedded credentials. A normal Space's persistent managed reservation is
  supports explicit HTTP single/pair reservations and one saved protected
  advanced node. Requires a valid named ordinary recovery route; V4 freezes
  exact node metadata and ciphertext. Restart holds until explicit Start;
  changed/deleted nodes never fall back or silently substitute.
- Advanced temporary routes support basic VLESS/VMess AEAD/Trojan with
  validated TLS, modern Shadowsocks AEAD, and basic Hysteria2 with verified
  QUIC TLS. No insecure TLS setting, arbitrary config, transport plugin,
  Reality/WebSocket/gRPC options, raw user flags, or arbitrary protocol chain.
  TLS routes may explicitly select a single public CA PEM for that session or
  for a reusable protected node until replacement. The server name is still
  validated; Windows trust is unchanged. Credential and CA are bound to exact
  node metadata in Windows CurrentUser DPAPI; ordinary endpoint export omits
  these records. Selection is explicit; editing/deleting does not retarget
  an existing temporary connection.
- HTTPS username/password entry for standard saved HTTPS proxies remains
  disabled; untrusted negative evidence is not a system-trust positive.
- Remote subscription retrieval is an explicit direct HTTPS operation
  (public IPv4 port 443, no redirects or cookies), disclosed before Fetch.
  Saved source URLs are CurrentUser DPAPI ciphertext bound to source IDs.
  Fetch merges supported unauthenticated unique endpoints only; it never
  refreshes automatically, replaces/removes previously saved nodes or
  activates a route. Advanced credential-bearing subscription parsing
  remains outside this import surface.
- The runtime chooser allows verified local ZIP or explicit acquisition of the
  pinned source via the system connection. The ZIP remains cached, not run
  until the selected managed route starts; each launch independently
  revalidates the archive. No release binary is added to the repository.
- Managed routing covers supported browser HTTP(S) destinations and refuses
  explicit local/private destinations. It is not an OS VPN, full WebRTC
  protection, or isolation against software running as the same Windows user.
