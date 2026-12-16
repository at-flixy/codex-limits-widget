using System.Diagnostics;
using System.Windows;
using System.Windows.Media;
using System.Windows.Threading;

namespace CodexLimitsWidget;

public partial class MainWindow
{
    private readonly DispatcherTimer _apiTimer = new() { Interval = TimeSpan.FromMinutes(5) };
    private ApiBalance? _balance;
    private BillingReader? _reader;
    private bool _showApi;
    private string? _apiProblem;
    private bool _needsLogin;
    private bool _sync;
    private DateTimeOffset _nextApiManual;
    private bool ApiFresh => _apiProblem is null && _balance?.IsFresh(DateTimeOffset.UtcNow) == true;
    public string ApiAmount => _balance?.Display ?? "—";
    public string ApiSmall => _balance is null ? "—" : _balance.Dollars switch
    {
        >= 999_950_000 or <= -999_950_000 => _balance.Dollars > 0 ? "$1B" : "-$1B",
        >= 1_000_000 or <= -1_000_000 => (_balance.Dollars/1_000_000m).ToString("$0.#M",System.Globalization.CultureInfo.InvariantCulture),
        >= 10_000 or <= -10_000 => (_balance.Dollars/1_000m).ToString("$0.#k",System.Globalization.CultureInfo.InvariantCulture),
        _ => ApiAmount
    };
    public Visibility ApiVisibility => _showApi ? Visibility.Visible : Visibility.Collapsed;
    public Visibility QuotaVisibility => !_showApi ? Visibility.Visible : Visibility.Collapsed;
    public string ApiStamp => _balance is null ? "Пока нет данных" :
        ApiFresh ? "Обновлено в " + DisplayTime(_balance.ObservedAt,"HH:mm")
        : "Снимок от " + DisplayTime(_balance.ObservedAt,"dd.MM · HH:mm");
    public string ApiHint => !ApiBalance.Configured
        ? "Укажите название организации в переменной CODEX_WIDGET_ORG и перезапустите виджет."
        : _reader is not null ? "" :
        _apiProblem ?? (!_sync ? "Чтобы видеть текущий баланс, войдите в OpenAI." :
        ApiFresh ? _balance?.Dollars switch { <= 0 => "Кредиты закончились", < 10 => "Меньше $10", _ => "" }
        : "Сохранённая сумма. Проверим ещё раз автоматически.");
    public string ApiToolTip => !ApiBalance.Configured ? "OpenAI API\n" + ApiHint : $"OpenAI API · {ApiBalance.Org}\n{ApiAmount} · {ApiStamp}\n{ApiHint}".TrimEnd();
    public string ApiAction => _reader is not null ? "Показать окно" : "Подключить OpenAI";
    public string ApiLevel => !ApiFresh ? "unknown" : _balance?.Dollars switch { null => "unknown", < 10 => "low", <= 30 => "medium", _ => "normal" };
    public Brush ApiColor => Palette.Balance(ApiLevel, Palette.Light);
    public Brush HintColor => ApiFresh ? ApiColor : _apiProblem is null ? Palette.Muted : Palette.Warning;
    public Brush AmountBrush => !ApiFresh || ApiLevel == "low" ? ApiColor : Palette.Text;
    public string BalanceLabel => _balance is not null && !ApiFresh ? "Последний баланс" : "Баланс кредитов";
    public Visibility SnapshotMark => _balance is null || ApiFresh ? Visibility.Collapsed : Visibility.Visible;
    private void SetupApi()
    {
        _balance = App.FixturePath is null ? ApiBalance.Load() : null;
        _sync = _balance?.Connected == true;
        _apiTimer.Tick += async (_,_) => { if (_sync && !_needsLogin) await ReadApiAsync(false); };
        if (!App.IsTestRun) _apiTimer.Start();
        Notify("");
    }
    private void ToggleApi(bool forceOpen = false)
    {
        if (_showApi && !forceOpen) { ToggleDetails(); return; }
        CloseDetails();
        _showApi = true;
        DetailsPopup.PlacementTarget = DetailsAnchor;
        Notify("");
        ShowDetails();
    }
    private void InvokeApiIndicator()
    {
        bool suppress = _taskbarPressBlocked || (_closedByMiniPress && Stopwatch.GetElapsedTime(_popupClosedStamp) < TimeSpan.FromMilliseconds(300));
        _taskbarPressBlocked = _closedByMiniPress = false;
        if (!(suppress && _showApi)) ToggleApi();
    }
    private async void OnApiAction(object sender, RoutedEventArgs e)
    {
        bool interactive = !_sync || _needsLogin || _reader is not null;
        if (interactive) CloseDetails();
        await ReadApiAsync(interactive);
    }
    private void OpenBilling(object sender, RoutedEventArgs e)
    {
        CloseDetails();
        try { Process.Start(new ProcessStartInfo(ApiBalance.Page) { UseShellExecute = true }); }
        catch { _apiProblem = "Не удалось открыть сайт OpenAI."; Notify(""); }
    }
    private async Task ReadApiAsync(bool interactive)
    {
        if (_exit || App.IsTestRun || !ApiBalance.Configured) return;
        if (!interactive && DateTimeOffset.UtcNow < _nextApiManual) return;
        if (_reader is not null) { if (interactive) _reader.Show(); return; }
        try
        {
            _nextApiManual = DateTimeOffset.UtcNow.AddSeconds(10);
            using var reader = _reader = new BillingReader();
            Notify("");
            var result = await reader.ReadAsync(interactive,_lifetime.Token);
            if (_exit) return;
            ApplyApiResult(result);
        }
        catch (OperationCanceledException) when (_exit) { }
        catch (Exception) { _apiProblem = "Не удалось открыть OpenAI. Повторите попытку."; _needsLogin = !_sync; }
        finally
        {
            _reader = null;
            Notify("");
        }
    }

    private void ApplyApiResult((decimal? Amount,string Status) result)
    {
        if (result.Status == "ok" && result.Amount is decimal amount)
        {
            _balance = new(ApiBalance.Org,amount,DateTimeOffset.UtcNow,true);
            _sync = true;
            _needsLogin = false;
            _apiProblem = null;
            try { if (!App.IsTestRun) _balance.Save(); }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            { _apiProblem = "Не удалось сохранить баланс на этом компьютере."; }
        }
        else
        {
            _needsLogin = result.Status is "login" or "org" || !_sync;
            _apiProblem = result.Status switch
            {
                "login" => "Войдите в OpenAI для обновления баланса.",
                "org" => $"В окне OpenAI выберите «{ApiBalance.Org}» и откройте Billing.",
                "amount" => "На странице Billing не удалось прочитать сумму.",
                "closed" => "Окно закрыто. Баланс не обновлён.",
                _ => "Нет ответа от OpenAI. Проверьте подключение."
            };
        }
    }
}
