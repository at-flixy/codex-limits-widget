using System.Windows;
using System.Windows.Media;

namespace CodexLimitsWidget;

public partial class MainWindow
{
    private void ChangeTheme(bool light)
    {
        Palette.Apply(light);
        if (_taskbar is not null) _taskbar.View.UseLightTheme = light;
        UpdateControls();
        RebuildDisplayedCards();
        Notify("");
    }

    public Geometry ProviderGlyph => (Geometry)Application.Current.Resources[
        _showApi ? "CreditsMark" : _showClaude ? "ClaudeMark" : "CodexMark"];
    public string PanelTitle => _showApi ? "OpenAI API" : ProviderTitle;
    public Brush PanelAccent => _showApi ? ApiColor : _showClaude ? Palette.Claude : Palette.Codex;
    public string Badge => _showApi ? ApiBalance.Org : PlanLabel switch {
        "PROLITE" or "PRO_LITE" => "Pro Lite", "TEAM" => "Team", "PRO" => "Pro",
        "MAX" => "Max", "PLUS" => "Plus", "FREE" => "Free", "BUSINESS" => "Business",
        "ENTERPRISE" => "Enterprise", _ => PlanLabel
    };
    public Visibility BadgeVisibility => Badge.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
    public Visibility PinVisibility => !_showApi && !_taskbarRequested ? Visibility.Visible : Visibility.Collapsed;
    private bool IsBusy => _showApi ? _reader is not null : _showClaude ? _claudeRefreshing : _refreshing;
    public string RefreshTip => IsBusy ? "Обновляем…" : !CanRefresh ? "Повторите через несколько секунд" : _showApi ? "Обновить баланс (F5)" : "Обновить лимиты (F5)";
    public Visibility RefreshVisibility => _showApi && (!_sync || _needsLogin) ? Visibility.Collapsed : Visibility.Visible;
    public Visibility ConnectVisibility => _showApi && ApiBalance.Configured && (!_sync || _needsLogin) ? Visibility.Visible : Visibility.Collapsed;
    public Visibility ApiHintVisibility => string.IsNullOrEmpty(ApiHint) ? Visibility.Collapsed : Visibility.Visible;
    public string UpdateLabel
    {
        get
        {
            if (IsBusy) return "Обновляем…";
            if (_showApi) return ApiStamp;
            if (DisplaySnapshot is not { } snapshot) return DisplayFailure is null ? "Подключаемся…" : "Нет данных";
            var time = DisplayTime(snapshot.FetchedAt, "HH:mm");
            if (DisplayStale && Cards.Count > 0) return $"Снимок от {DisplayTime(snapshot.FetchedAt,"dd.MM · HH:mm")}";
            if (DisplayFailure is not null || snapshot.Status == "unavailable") return "Нет свежих данных";
            return $"Обновлено в {time}";
        }
    }
    public Brush UpdateColor => (_showApi ? !ApiFresh : DisplayStale || DisplayFailure is not null) && !IsBusy ? Palette.Warning : Palette.Muted;
    public string UpdateDetail => _showApi ? (ApiFresh ? $"Баланс {ApiBalance.Org} · обновление каждые 5 минут" : ApiToolTip)
        : DisplayFailure ?? DisplaySnapshot?.Message ?? "Автообновление раз в минуту · местное время";
    public string CreditSummary
    {
        get
        {
            if (string.IsNullOrWhiteSpace(CreditsText)) return "";
            if (_showClaude) return CreditsText == "Доп. использование: выключено" ? "" : "Доп. расход включён";
            return string.Join("  ·  ", CreditsText.Split("  ·  ",StringSplitOptions.RemoveEmptyEntries)
                .Where(x => x is not ("Доп. кредиты: 0" or "Доступных сбросов: 0"))
                .Select(x => x.Replace("Доступных сбросов: ", "Сбросы: ").Replace("Доп. кредиты: ", "Кредиты: ")));
        }
    }
    public Visibility SummaryVisibility => _showApi || string.IsNullOrEmpty(CreditSummary) || DisplayStale ? Visibility.Collapsed : Visibility.Visible;
}
