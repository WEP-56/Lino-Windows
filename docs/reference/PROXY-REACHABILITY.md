# Checking an endpoint in Space settings

Select a fixed HTTP, HTTPS or SOCKS5 route (named or manual) and choose **Check TCP reachability**. Lino attempts a connection to that validated address and reports reachability or failure. DNS lookup may be required for a hostname. No other destination is used, no payload is sent, and no settings, route or credential is changed. Replacing the selection or closing the settings cancels a pending check.

The elapsed number is hostname resolution plus a TCP handshake. A reachable address is not evidence of TLS, proxy protocol, authentication, traffic forwarding, exit-IP, or Space isolation. To validate the GUI on Windows, use an owned local TCP listener and an unused local port, then change the selection during a check and confirm that only the current selection can show a result. No third-party test URL is necessary.
