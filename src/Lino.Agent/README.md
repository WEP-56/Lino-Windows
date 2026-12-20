# Local Agent bridge

The Settings → Agent listener is off by default. Enabling it opens a same-account named pipe, not a network service, and does not grant a client access. Each local connection needs separate approval in the foreground ordinary Lino window. Unpaired requests are denied. The prompt identifies the local Windows account, not a verified client application.

## Connect

- **MCP:** Copy the stdio setup from Lino, or configure the packaged `lino-agent.exe` with args `["mcp"]`. The configuration has no credentials and copying it neither starts the listener nor modifies another app. From the client, call `lino_connect` only when you want to connect; keep Lino in the foreground and approve the prompt. A successful acknowledgement means only that approval was requested. After approving, use `lino_space` or `lino_tab` with action `list`.
- **CLI:** Run `lino-agent.exe connect tabs`, `connect spaces`, or `connect status` in an interactive terminal. Focus Lino during the short delay and approve the prompt, then return to the terminal and press Enter. This is a one-shot read; the connection is revoked when it finishes.
- **Disconnect:** Use `lino_disconnect` or revoke the numbered connection in Settings → Agent. Each connection expires in an hour, and turning off the listener or exiting Lino revokes all. Graceful MCP shutdown also revokes its connection. Use Refresh in Agent Settings to reflect external disconnects or expiry. Revocation stops future reads and pending confirmations, not data already returned. Pending approval can be withdrawn by the client before it is granted.

Each grant is in process memory and pinned to the ordinary Space approved in Lino. Choosing a different workspace does not move the grant. Private and managed-only windows are excluded. The agent can list tab titles and website origins in the permitted Space, not full URLs, file paths, private tabs, page text, cookies or credentials. Tab titles may themselves contain sensitive information.

## Optional, separate requests

Tab switching, in-page search, and closing the foreground tab are distinct default-off switches. An approved MCP client can call `lino_request_tab_focus` with `space` and `tab`, or `lino_request_find_in_page` with `space`, `tab`, and `query`. Keep the matching Space active in the foreground normal browser. Each proposal requires a separate default-No confirmation; accepting never grants another action. A stale document, changed Space, revoked connection, suspended browser or denied prompt does not execute the request. No page content or match counts are returned. Do not automatically retry requests.

For an explicit request to close the current ordinary tab, an approved MCP client can call the separately enabled lino_request_tab_close with space and tab IDs. It cannot close a background, pinned, favorite, private, or managed tab. The confirmation defaults to No and warns about unsaved work; normal Reopen Closed Tab restores the tab, not lost form input. The default-off lino_request_blank_tab accepts only the approved foreground Space ID and asks for a separate default-No confirmation. Approving opens exactly one built-in about:blank tab, with no URL parameter or website navigation. There is no direct website navigation, script execution, batch API, element input or page/DOM export. `lino-agent.exe launch` is an explicit request to open the installed browser, not to pair or enable access.

## Verification limits

- `dotnet run --project tests/Lino.Agent.Checks` checks grant lifetime/revocation, framing and redaction with fake state.
- `dotnet run --project tests/Lino.Agent.WindowsSmoke -- <lino-agent.exe>` checks the actual ACL, named pipe, CLI and stdio against a synthetic transport host; it does not verify production authorization.
- `dotnet run --project tests/Lino.Chrome.WindowsSmoke -- --agent-find` requires interactive Windows and Evergreen WebView2. It drives only the fixture's own approval dialogs with disposable loopback pages and verifies the real browser's approval, Space boundary, independent revoke during a pending Find, and stale-request rules over the production pipe; When given a second argument pointing to the built lino-agent.exe (as in Windows CI), the fixture additionally verifies real packaged stdio approval, same-Space read, cross-Space denial, and independent disconnect through the production browser. Close an existing Lino first so the synthetic bridge does not share its pipe.
