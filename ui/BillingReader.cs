using Microsoft.Web.WebView2.Core;
using System.Text.Json;
using System.Windows;
using System.Windows.Interop;

namespace CodexLimitsWidget;

// A dedicated WebView2 profile keeps sign-in inside the browser. No cookie export,
// API key, private endpoints, network interception, or model calls.
internal sealed class BillingReader : IDisposable
{
    private const string ReadText = """
    (expectedOrg => {
      if (!expectedOrg) return 'org';
      if (location.origin !== 'https://platform.openai.com' ||
          !/^\/settings\/organization\/billing(?:\/overview)?\/?$/.test(location.pathname)) return 'page';
      const shown = e => e.getClientRects().length > 0;
      const org = [...document.querySelectorAll('button')].some(b =>
        shown(b) && (b.innerText||'').split('\n').some(t => t.trim() === expectedOrg) &&
        /Organization|Организация/i.test(b.innerText));
      if (!org) return [...document.querySelectorAll('button')].some(b=>shown(b) && /Organization|Организация/i.test(b.innerText)) ? 'org' : 'wait';
      const labels = [...document.querySelectorAll('span,h1,h2,h3,div')].filter(e =>
         shown(e) && /^(API credit balance|Credit balance|Баланс (?:API[- ]?)?кредитов(?: API)?)$/i.test((e.innerText||'').trim()));
      for (const label of labels) for (const el of [label.nextElementSibling, label.parentElement?.nextElementSibling]) {
        if (!el || !shown(el)) continue;
        const t = (el.innerText||'').trim().split('\n')[0].trim();
        if (t.length < 36 && t.includes('$')) return t;
      }
      return 'amount';
    })
    """;
    private static readonly string ReadBalance = ReadText + "(" + JsonSerializer.Serialize(ApiBalance.Org) + ")";
    private readonly Window window = new() {
        Title = "OpenAI API · Выберите организацию в разделе Billing", Width = Math.Min(1160, SystemParameters.WorkArea.Width),
        Height = Math.Min(820, SystemParameters.WorkArea.Height), WindowStartupLocation = WindowStartupLocation.CenterScreen,
        Background = System.Windows.Media.Brushes.White
    };
    private CoreWebView2Controller? controller;
    private bool closed;
    private nint hwnd;
    public bool Visible => window.IsVisible;
    public void Show()
    {
        if (closed) return;
        window.Show();
        if (controller is not null) { Resize(); controller.IsVisible = true; }
        window.Activate();
    }
    private void Resize()
    {
        if (closed || controller is null) return;
        var scale = System.Windows.Media.VisualTreeHelper.GetDpi(window).DpiScaleX;
        var root = window.Content as FrameworkElement;
        var width = root?.ActualWidth is > 0 ? root.ActualWidth : window.Width;
        var height = root?.ActualHeight is > 0 ? root.ActualHeight : window.Height;
        controller.Bounds = new System.Drawing.Rectangle(0,0,(int)(width*scale),(int)(height*scale));
        controller.NotifyParentWindowPositionChanged();
    }
    public async Task<(decimal? Amount, string Status)> ReadAsync(bool interactive, CancellationToken token)
    {
        window.Content = new System.Windows.Controls.Grid();
        window.Closed += (_,_) => { closed = true; controller?.Close(); controller = null; };
        window.SizeChanged += (_,_) => Resize();
        window.LocationChanged += (_,_) => Resize();
        hwnd = new WindowInteropHelper(window).EnsureHandle();
        if (interactive) Show();
        var env = await CoreWebView2Environment.CreateAsync(null, Path.Combine(ApiBalance.Root, "BillingProfile")).WaitAsync(TimeSpan.FromSeconds(16), token);
        if (closed) return (null,"closed");
        var creation = env.CreateCoreWebView2ControllerAsync(hwnd);
        try { controller = await creation.WaitAsync(TimeSpan.FromSeconds(16),token); }
        catch
        {
            _ = CloseLateControllerAsync(creation);
            throw;
        }
        if (closed) { controller.Close(); return (null,"closed"); }
        Resize();
        controller.IsVisible = window.IsVisible;
        var web = controller.CoreWebView2;
        web.Settings.AreHostObjectsAllowed = false;
        web.Settings.IsWebMessageEnabled = false;
        web.Settings.IsPasswordAutosaveEnabled = false;
        web.Settings.IsGeneralAutofillEnabled = false;
        web.DownloadStarting += (_,e) => e.Cancel = true;
        web.PermissionRequested += (_,e) => e.State = CoreWebView2PermissionState.Deny;
        web.NewWindowRequested += (_,e) => e.Handled = true;
        web.NavigationStarting += (_,e) => {
            if (!Uri.TryCreate(e.Uri, UriKind.Absolute, out var uri) || uri.Scheme != "https" || !uri.IsDefaultPort ||
                !(uri.Host == "openai.com" || uri.Host.EndsWith(".openai.com", StringComparison.OrdinalIgnoreCase) ||
                  uri.Host is "accounts.google.com" or "login.microsoftonline.com" or "login.live.com" or "appleid.apple.com" or "auth0.openai.com" or "auth.chatgpt.com"))
                e.Cancel = true;
        };
        web.SourceChanged += (_,_) => {
            if (!closed && Uri.TryCreate(web.Source, UriKind.Absolute, out var uri))
                window.Title = uri.Host + "   ·   OpenAI API   ·   Выберите организацию → Billing";
        };
        web.Navigate(ApiBalance.Page);
        var start = DateTimeOffset.UtcNow;
        string status = "timeout";
        bool redirected = false;
        while (!closed && DateTimeOffset.UtcNow - start < (Visible ? TimeSpan.FromMinutes(10) : TimeSpan.FromSeconds(28)))
        {
            await Task.Delay(650, token);
            if (closed) break;
            if (!Uri.TryCreate(web.Source,UriKind.Absolute,out var uri)) continue;
            if (uri.Host != "platform.openai.com" || uri.AbsolutePath.StartsWith("/login"))
            {
                if (uri.Scheme == "https" && uri.Host != "challenges.cloudflare.com") status = "login";
                if (!Visible && status == "login" && (DateTimeOffset.UtcNow-start).TotalSeconds > 9) break;
                continue;
            }
            if (!uri.AbsolutePath.StartsWith("/settings/organization/billing", StringComparison.Ordinal))
            {
                if (Visible && !redirected && uri.AbsolutePath is "/" or "/docs/overview" or "/chat" or "/overview")
                { redirected = true; web.Navigate(ApiBalance.Page); }
                continue;
            }
            string? text;
            try { text = JsonSerializer.Deserialize<string>(await web.ExecuteScriptAsync(ReadBalance).WaitAsync(TimeSpan.FromSeconds(5),token)); }
            catch (JsonException) { continue; }
            if (closed) break;
            if (ApiBalance.TryAmount(text, out var amount)) return (amount,"ok");
            status = text is "org" or "amount" ? text : "timeout";
        }
        return (null,closed ? "closed" : status);
    }
    private static async Task CloseLateControllerAsync(Task<CoreWebView2Controller> pending)
    {
        try { (await pending).Close(); } catch { }
    }
    public void Dispose()
    {
        if (!closed) window.Close();
    }
}
