using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using Lino.Windows.Engine;

namespace Lino.Engine.WindowsSmoke;

// This is a human-observed diagnostic of native WebView2 behavior, not a CI pass condition.
internal static class PasswordAutofillSmoke
{
    internal const string Switch = "--password-autofill-probe";
    private const string Prefix = "password-fixture/";
    private const string Normal = "password-probe-normal";
    private const string Clean = "password-probe-clean";

    internal static async Task<int> RunAsync(TabSurface surface, Window window, Fixture fixture)
    {
        surface.PasswordAutosaveForSpace = id => id == Normal;
        surface.GeneralAutofillForSpace = _ => false;
        var done = new TaskCompletionSource<int>(TaskCreationOptions.RunContinuationsAsynchronously);
        var layout = new DockPanel();
        var commands = new WrapPanel { Margin = new Thickness(8) };
        var help = new TextBlock { TextWrapping = TextWrapping.Wrap, Margin = new Thickness(8,0,8,8) };
        DockPanel.SetDock(commands, Dock.Top);
        DockPanel.SetDock(help, Dock.Top);
        layout.Children.Add(commands);
        layout.Children.Add(help);
        window.Content = null;
        layout.Children.Add(surface);
        window.Content = layout;

        async Task Show(string space, string tab, string page, bool ephemeral, string instruction)
        {
            commands.IsEnabled = false;
            try
            {
                surface.IsEphemeralSpace = ephemeral ? id => id == Normal : null;
                surface.CloseTab(tab); // Repeat a step as a fresh navigation in the same disposable profile.
                if (!await surface.ShowAsync(space, tab, fixture.Url + Prefix + page))
                    throw new InvalidOperationException("The disposable password probe page did not open.");
                help.Text = instruction;
            }
            finally { commands.IsEnabled = true; }
        }

        void Add(string title, Func<Task> action)
        {
            var button = new Button { Content = title, Margin = new Thickness(0,0,8,6), Padding = new Thickness(8,3,8,3) };
            button.Click += async (_,_) =>
            {
                try { await action(); }
                catch (Exception error)
                {
                    // Keep diagnostic output independent of form contents.
                    help.Text = "Probe navigation failed: " + error.GetType().Name;
                }
            };
            commands.Children.Add(button);
        }

        const string first = "Type only the printed synthetic credentials. Submit and explicitly accept the native Save prompt if it appears.";
        const string check = "Focus the field and inspect native suggestions. If offered, choose the synthetic credential. An outline indicates WebView2 marked the field autofilled.";
        const string empty = "Use the same origin but a separate profile. Verify the synthetic account is not suggested; do not enter or save anything here.";
        Add("1. Seed", () => Show(Normal,"password-seed","seed",false,first));
        Add("2. Standard", () => Show(Normal,"password-static","static",false,check));
        Add("3. Delayed", () => Show(Normal,"password-delayed","delayed",false,check));
        Add("4. Clean Space", () => Show(Clean,"password-clean","static",false,empty));
        Add("5. InPrivate", () => Show(Normal,"password-private","static",true,empty));
        Add("Close probe", () => { done.TrySetResult(0); return Task.CompletedTask; });

        void OnClosing(object? sender, CancelEventArgs e)
        {
            e.Cancel = true;
            done.TrySetResult(0);
        }
        window.Closing += OnClosing;
        try
        {
            await Show(Normal,"password-seed","seed",false,first);
            return await done.Task;
        }
        finally
        {
            window.Closing -= OnClosing;
            surface.IsEphemeralSpace = null;
        }
    }

    internal static bool TryGetPage(string method, string path, out string html)
    {
        const string seed = "/" + Prefix + "seed", ordinary = "/" + Prefix + "static";
        const string delayed = "/" + Prefix + "delayed", submitted = "/" + Prefix + "submitted";
        const string form = """
            <form method="post" action="/password-fixture/submitted">
            <p><label>Username <input name="username" autocomplete="username" required></label></p>
            <p><label>Password <input type="password" name="password" autocomplete="current-password" required></label></p>
            <button type="submit">Sign in to the fixture</button>
            </form>
            """;
        string? body = (method, path) switch
        {
            ("GET", seed) => "<h1>Synthetic login</h1><p>Only use fixture-user@example.invalid / Lino-Fake-Login-573!</p>" + form,
            ("GET", ordinary) => "<h1>Ordinary login form</h1>" + form,
            ("GET", delayed) => """
                <h1>Delayed login form</h1>
                <button id="mount" type="button">Mount login form</button><div id="host"></div>
                <script>
                document.getElementById('mount').onclick=() => {
                  document.getElementById('mount').remove();
                  setTimeout(() => document.getElementById('host').append(
                    document.getElementById('fixture').content.cloneNode(true)), 350);
                };
                </script>
                """ + "<template id=\"fixture\">" + form + "</template>",
            ("POST", submitted) => "<h1>Synthetic sign-in complete</h1><p>If WebView2 offers to save the synthetic account, deliberately choose Save.</p>",
            _ => null
        };
        html = body is null ? "" : """
            <title>Lino native password diagnostic</title>
            <style>
            body { font: 16px system-ui; margin: 24px; color-scheme: light dark; }
            input:autofill { outline: 2px solid #218739; }
            </style>
            """ + body;
        return body is not null;
    }
}
