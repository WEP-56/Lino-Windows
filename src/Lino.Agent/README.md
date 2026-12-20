# Local Agent bridge

With the Windows browser running, enable **Allow read-only local access** under Settings → Agent. It is off by default. The bridge has no TCP listener. Only local processes running as your Windows account are allowed: the server pipe grants the current user and denies network logons. Enabling it lets those processes read the permitted Space name, tab titles and website origins. Disabling it closes the endpoint. Titles themselves may contain sensitive information.

`lino-agent.exe status`, `spaces`, `space list`, and `tabs [--space <id|name>]` read the running browser. Use `--json` for structured output. Without a filter, tabs come from the allowed Space. An explicit filter cannot access another Space. The reported URL is the site origin: full URLs, file paths, query parameters, fragments, credentials, page contents and cookies are not exported.

For a local MCP client, configure the executable path to `lino-agent.exe` with args `["mcp"]` and stdio transport. No server URL, token or web origin is involved. Read-only tools: `lino_space` and `lino_tab`, action `list`. Metadata operations work independently of the browser; tool calls return an explicit error if it is unavailable.

### Workspace boundary

**Agent workspace** in Settings → Agent follows the currently selected normal
Space by default, or can be set to one explicitly chosen Space. A deleted
selection grants no access until you explicitly select another scope. Private
windows are excluded; a focused private window suspends metadata listing. The
workspace choice limits metadata and does not grant foreground actions. A
fixed workspace must still be selected in the foreground normal browser window
before either optional action can be requested and separately approved.

### Optional tab switching

**Allow tab switch requests** is a separate, default-off switch in Settings → Agent. With local access and tab switch requests enabled, `lino-agent.exe tab request-focus <space-id> <tab-id>` or `lino_request_tab_focus` (MCP arguments: `space` and `tab`) requests a **single switch to an already loaded tab**. Copy the full IDs from the tab list, not a name or short ID. Leave the normal browser window in the foreground with the matching Space selected when the request arrives. Send from a local client while Lino stays in the foreground; a focused terminal is not the browser foreground. It won't raise the browser or search other windows or Spaces. Private windows, unloaded tabs, and stale proposals are excluded.

Click **Yes** in the browser to allow that switch only. No action follows denial. The CLI/MCP acknowledgement reports the request, not the actual switch; do not automatically retry. There is no direct navigation, script execution, batch API, element input or page/DOM export.


### Optional find in page

Enable **Allow find-in-page requests** separately (off by default) in Settings → Agent. Run `lino-agent.exe tab request-find <space-id> <tab-id> <query>` or use `lino_request_find_in_page` with `space`, `tab` and `query`. It can only propose finding a short literal string in the already loaded tab currently on screen, and the person has to approve that exact text in Lino. Requests to switch and find share one confirmation at a time and a 30-second cooldown. Use the local client while keeping Lino in the foreground. The request returns only a confirmation acknowledgement, never page text, matches or whether the person approved. Switching documents clears the proposed search.

Developer checks: `dotnet run --project tests/Lino.Agent.Checks` exercises request framing, redaction and tool dispatch with synthetic in-memory state. Windows acceptance: enable Local Agent, open two Spaces with different tabs, run CLI and MCP list commands, switch Spaces, disable and verify both clients now fail. For find, use two loaded tabs in a disposable profile. Keep the target tab on screen, confirm the shown query, and verify only the local find UI displays matches. Switch tabs or navigate and verify the approved text is cleared. Repeat declining and disabling the permission; neither case may open the UI. Fixture tests are not a replacement for a real Windows ACL/UI run.

Windows-only fixture (close Lino before running): `dotnet run --project tests/Lino.Agent.WindowsSmoke -- <path-to-lino-agent.exe>`. Uses the actual dispatcher and named pipe, inspects the server ACL, queries a synthetic tab through the published CLI, and checks that disabling the endpoint makes the client fail. It does not access browser profiles.

## Compatibility with macOS Lino

| macOS entry point | Windows preview |
| --- | --- |
| `spaces`, `space list`, `tabs --space <id or name>`, JSON output | Available. Scoped to the UI-selected normal Space or one explicitly chosen in Settings; no persistent Agent session. The tab list includes stable full tab IDs, short display IDs, their Space, and loading state. Private windows are never reported. |
| `health` bridge call | Available as `lino-agent.exe health` (or `status`). A success confirms that the opted-in browser bridge answered. |
| Native auto-launch, `setup`, client-specific Skills | `lino-agent.exe launch` explicitly starts or activates the adjacent Windows browser. Read commands never start it, opt it in, change PATH, or write into other clients' settings. |
| stdio MCP tool discovery | `lino_space` and `lino_tab` for listing, plus optional `lino_request_tab_focus` and `lino_request_find_in_page` requests, with MCP version negotiation from 2024-11-05 through 2025-11-25. Unknown actions are rejected rather than treated as successful no-ops. |
| Agent binding/creation, navigation, page observations, recording, page automation and evaluation | Not available through the Agent bridge. Do these manually in the browser UI. |

If the read-only bridge is disabled but the browser needs to open, run `lino-agent.exe launch`, then opt in under **Settings → Agent → Allow read-only local access** if you want these reads. No web operations run from this command.

The opt-in Windows shell fixture `dotnet run --project tests/Lino.Chrome.WindowsSmoke -- --agent-find` exercises the real browser window, current-user pipe and confirmation dialog against two synthetic loopback documents. Close Lino first and leave the test window in the foreground; it uses a disposable in-memory session and separate WebView2 profile. Checks cover default No, a stale document, accepted local search, and clearing on navigation.

Settings → Agent → **Copy MCP JSON** provides a local stdio stanza for the
helper beside the installed browser, if present. Paste or adapt it in your MCP
client yourself; copying never launches, opts in, or modifies another
application. The listener status describes Lino's local endpoint, not a paired
or authenticated client session.
