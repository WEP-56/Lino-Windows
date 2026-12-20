# Checking an endpoint in Space settings

Select a fixed HTTP, HTTPS or SOCKS5 route (named or manual) and choose **Check TCP reachability**. Lino attempts a connection to that validated address and reports reachability or failure. DNS lookup may be required for a hostname. No other destination is used, no payload is sent, and no settings, route or credential is changed. Replacing the selection or closing the settings cancels a pending check.

The elapsed number is hostname resolution plus a TCP handshake. A reachable address is not evidence of TLS, proxy protocol, authentication, traffic forwarding, exit-IP, or Space isolation. To validate the GUI on Windows, use an owned local TCP listener and an unused local port, then change the selection during a check and confirm that only the current selection can show a result. No third-party test URL is necessary.

## Using a local sing-box service

In the proxy importer, choose **Open sing-box JSON** and preview the detected
loopback listeners. A supported listener is an existing unauthenticated
`mixed` or `http` inlet (imported as HTTP), or a `socks` inlet (imported
as SOCKS5), explicitly bound to `127.0.0.1` or `::1` with a valid port.
The importer does not read outbound settings into Lino; it saves only the
local endpoint and a generated label. Authentication, TLS and non-loopback
listeners are not imported. HTTP listeners must permit HTTP/1. See the
[sing-box inbound documentation](https://sing-box.sagernet.org/configuration/inbound/)
for supported source configuration forms.

Start and manage the service separately, and choose the new saved endpoint
for a Space. Importing does not send traffic, activate the route, start
sing-box, or install any binaries. This integration does not implement macOS
sing-box lifecycle or subscription management. The native proxy fixture
tests an imported listener against a synthetic HTTP server and the
shipping WebView2 route; it is not a test of the sing-box binary.
