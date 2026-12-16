using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Text.Json;
using System.Globalization;
namespace CodexLimitsWidget;
public partial class MainWindow
{
    private async Task ReviewAsync(string path, Action<string,bool> Check)
    {
        if (!App.IsTestRun || App.FixturePath is null) throw new InvalidOperationException();
        // Run after the real popup and input checks. Render the same controls off-screen.
        CloseDetails();
        _taskbarRequested = true;
        DetailsPopup.Child = null;
        DetailsSurface.DataContext = this;
        var now = _now = DateTimeOffset.UtcNow;
        var reset = now.ToUnixTimeSeconds()+40000;
        var bar = new TaskbarCombinedView { DataContext = this,HorizontalAlignment=HorizontalAlignment.Left };
        var frame = new StackPanel { Orientation=Orientation.Vertical, HorizontalAlignment=HorizontalAlignment.Left,VerticalAlignment=VerticalAlignment.Top };
        frame.Children.Add(DetailsSurface);
        frame.Children.Add(bar);
        var host = new Window {ShowInTaskbar=false,ShowActivated=false,Opacity=0,WindowStyle=WindowStyle.None,
           Width=600,Height=1100,Content=frame,DataContext=this,Left=0,Top=0};
        host.Show();
        await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
        var main = new LimitWindow("codex:secondary","Неделя",58,reset,10080);
        var f = new LimitWindow("claude:five_hour","5 часов",73,reset-30000,300);
        var w = new LimitWindow("claude:seven_day","Неделя",82,reset+86400,10080);
        var normal = new UsageSnapshot(now,"ready",null,"test",new[]{main},"Доп. кредиты: 0  ·  Доступных сбросов: 1");
        var claude = new UsageSnapshot(now,"ready",null,"test",new[]{f,w},"Доп. использование: выключено");
        void Api(decimal? amount,string status)
        {
            ApplyApiResult((amount,status));
            _showApi=true;
            Notify("");
        }
        async Task Layout()
        {
            Notify("");
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
            host.UpdateLayout();
            await Dispatcher.InvokeAsync(()=>{},DispatcherPriority.ContextIdle);
            host.UpdateLayout();
        }
        static IEnumerable<T> Nodes<T>(DependencyObject obj) where T : DependencyObject
        {
            if(obj is T current) yield return current;
            for(int i=0;i<VisualTreeHelper.GetChildrenCount(obj);i++)
                foreach(var node in Nodes<T>(VisualTreeHelper.GetChild(obj,i))) yield return node;
        }
        void Save(FrameworkElement visual, string name, double scale=1, bool background=false)
        {
            int dx=background?12:0,dy=background?8:0;
            var width=visual.ActualWidth+2*dx;
            var height=visual.ActualHeight+2*dy;
            var rendered = new DrawingVisual();
            using(var g=rendered.RenderOpen())
            {
                if (background) g.DrawRectangle(WidgetColors.Brush(Palette.Light?"#EEF1F6":"#191D23"),null,new Rect(0,0,width,height));
                g.DrawRectangle(new VisualBrush(visual){Stretch=Stretch.Fill,ViewboxUnits=BrushMappingMode.Absolute,Viewbox=new Rect((Point)VisualTreeHelper.GetOffset(visual),visual.RenderSize)},null,new Rect(dx,dy,visual.ActualWidth,visual.ActualHeight));
            }
            var bitmap=new RenderTargetBitmap((int)Math.Ceiling(width*scale),(int)Math.Ceiling(height*scale),96*scale,96*scale,PixelFormats.Pbgra32);
            bitmap.Render(rendered);
            int stride=bitmap.PixelWidth*4;
            byte[] pixels = new byte[stride*bitmap.PixelHeight];
            bitmap.CopyPixels(pixels,stride,0);
            int distinct=0;
            for(int i=4;i<pixels.Length;i+=4)
                if(Math.Abs(pixels[i]-pixels[0])+Math.Abs(pixels[i+1]-pixels[1])+Math.Abs(pixels[i+2]-pixels[2])>75) distinct++;
            Check("visible pixel content "+name, distinct > 32);
            if(visual==bar)
            {
                var colors=new[]{bar.CodexTint,bar.ClaudeTint,Palette.Balance(ApiLevel,light:Palette.Light)};
                foreach(var tint in colors)
                {
                    var color=((SolidColorBrush)tint).Color;
                    int matches=0;
                    for(int i=0;i<pixels.Length;i+=4)
                        if(Math.Abs(pixels[i]-color.B)+Math.Abs(pixels[i+1]-color.G)+Math.Abs(pixels[i+2]-color.R)<24) matches++;
                    Check(name+" includes ring "+color,matches>10);
                }
            }
            SavePng(bitmap,Path.Combine(path,name+".png"));
        }
        static double Lum(Brush brush)
        {
            var rgb=((SolidColorBrush)brush).Color;
            double V(double c)=> c<=0.04045 ? c/12.92 : Math.Pow((c+0.055)/1.055,2.4);
            return 0.2126*V(rgb.R/255d)+0.7152*V(rgb.G/255d)+0.0722*V(rgb.B/255d);
        }
        static double Contrast(Brush a,Brush b)=> (Math.Max(Lum(a),Lum(b))+.05)/(Math.Min(Lum(a),Lum(b))+.05);
        var contrast = new List<object>();
        foreach(var light in new[]{false,true})
        {
            var key=light?"light":"dark";
            _desktopMenu.Checked=false;_taskbarMenu.Checked=true;
            bar.UseLightTheme=light;
            ChangeTheme(light);
            SelectProvider(false);
            _balance=null;_sync=false;_apiProblem=null;
            ApplySnapshot(normal);
            ApplyClaudeSnapshot(claude);
            Api(42.50m,"ok");
            SelectProvider(false);
            await Layout();
            Check(key+" footer concise",CreditSummary=="Сбросы: 1" && UpdatedLabel.Text.StartsWith("Обновлено"));
            Check(key+" consistent size",DetailsSurface.ActualWidth==PopupWidth && DetailsSurface.ActualHeight<=200 && bar.ActualWidth==236);
            var dial = Nodes<QuotaDial>(QuotaItems).Single();
            Check(key+" segmented weekly ring",dial.IsVisible && dial.Percent==58 && dial.Ink==Palette.Codex);
            Check(key+" reset date in local time",Nodes<TextBlock>(QuotaItems).Any(t=>t.IsVisible && t.Text.EndsWith(DisplayTime(DateTimeOffset.FromUnixTimeSeconds(reset),"HH:mm"))));
            Check(key+" desktop quota mirrors taskbar",DesktopPercent==58 && DesktopInk==Palette.Codex);
            Check(key+" no clipping",CardsScroll.ScrollableWidth==0 && CardsScroll.ScrollableHeight==0);
            var bg=(Brush)Application.Current.Resources["WindowBrush"];
            var fg=(Brush)Application.Current.Resources["TextBrush"];
            Check(key+" theme bound: "+DetailsSurface.Background+" / "+bg+" - "+UpdatedLabel.Foreground+" / "+Palette.Muted,DetailsSurface.Background==bg && UpdatedLabel.Foreground==Palette.Muted);
            foreach(var (role,brush) in new[]{("main",fg),("secondary",Palette.Muted),("codex",Palette.Codex),("claude",Palette.Claude),("api",ApiColor),("warning",Palette.Warning),("error",Palette.Danger)})
            {
                var ratio=Contrast(bg,brush);
                Check(key+" "+role+" contrast at least 4.5",ratio>=4.5);
                contrast.Add(new { key,role,ratio=Math.Round(ratio,2) });
            }
            foreach(var scale in new[]{1d,1.25,1.5,2d})
            {
                var suffix=(int)(scale*100);
                Save(bar,key+"-bar-"+suffix,scale,true);
                Save(DetailsSurface,key+"-codex-"+suffix,scale);
                var rect=TaskbarHost.Fit(new Rect(-1920,0,1920,48*scale),new Rect(-300,0,300,48*scale),-1100,scale,out var small);
                Check(key+" layout "+suffix,rect.HasValue && !small && rect.Value.Width==Math.Ceiling(236*scale) && rect.Value.Right<=-300-8*scale && rect.Value.Bottom<=48*scale);
            }
            Check(key+" API tooltip linebreaks",!ApiToolTip.Contains("\\n") && ApiToolTip.Contains('\n'));
            foreach(var (indicator,label) in new[]{(bar.CodexAnchor,"Codex"),(bar.ClaudeAnchor,"Claude"),(bar.ApiAnchor,"API")})
                Check(key+" "+label+" accessible",AutomationProperties.GetName(indicator).Contains(label) && indicator.ActualWidth>=30 && indicator.ActualHeight>=24);
            bar.SetCompact(true); await Layout();
            Check(key+" narrow rings only",bar.ActualWidth==96 && bar.ApiAnchor.ActualWidth==32 && !bar.ApiLabel.IsVisible && bar.ApiAnchor.ActualHeight>=24);
            Save(bar,key+"-compact",2,true);
            bar.SetCompact(false); await Layout();
            Check(key+" re-expand",bar.ActualWidth==236 && bar.ApiAnchor.ActualWidth==92);
            bar.ActiveButton = bar.CodexAnchor; await Layout();
            Save(bar,key+"-selected",2,true);
            bar.ActiveButton = null;
            Check(key+" focusable indicators",new[]{bar.CodexAnchor,bar.ClaudeAnchor,bar.ApiAnchor}.All(c=>c.Focusable && KeyboardNavigation.GetIsTabStop(c)));
            Check(key+" keyboard focus cycles in popup",KeyboardNavigation.GetTabNavigation(DetailsSurface)==KeyboardNavigationMode.Cycle && CloseButton.Focusable);
            var menu=_tray.ContextMenuStrip!;
            menu.Show(new System.Drawing.Point(24,24));
            menu.Items[1].Select();
            using(var bitmap=new System.Drawing.Bitmap(menu.Width,menu.Height))
            {
                menu.DrawToBitmap(bitmap, new System.Drawing.Rectangle(0,0,bitmap.Width,bitmap.Height));
                bitmap.Save(Path.Combine(path,key+"-tray.png"));
            }
            var rows=menu.Items.OfType<System.Windows.Forms.ToolStripMenuItem>().ToArray();
            Check(key+" menu values", rows.Take(3).Select(r=>r.ShortcutKeyDisplayString).SequenceEqual(new[]{"58%","73%","$42.50"}));
            Check(key+" mode-aware menu",!_trayPin.Available);
            menu.Close();
            WidgetMenu.PlacementTarget=MiniButton;
            WidgetMenu.IsOpen=true;
            await Layout();
            Save(WidgetMenu,key+"-menu",1.5);
            Check(key+" desktop menu", WidgetMenu.IsOpen && WidgetMenu.ActualHeight>160 && WidgetMenu.ActualWidth>180);
            WidgetMenu.IsOpen=false;
            SelectProvider(true);await Layout();
            Check(key+" Claude hides disabled extras",CreditSummary=="" && Cards.Count==2 && Cards[0].ValueBrush==Palette.Claude);
            Check(key+" separate dials for both Claude windows",Nodes<QuotaDial>(QuotaItems).Select(d=>d.Percent).SequenceEqual(new[]{73d,82d}));
            Save(DetailsSurface,key+"-claude",1.5);
            Api(42.50m,"ok");await Layout();
            Check(key+" active API",UpdateLabel.StartsWith("Обновлено") && ApiHintVisibility==Visibility.Collapsed && ApiValue.Text=="$42.50" && ConnectVisibility==Visibility.Collapsed);
            Save(DetailsSurface,key+"-api",1.5);
            Save(MiniRoot,key+"-mini",2,true);
            Check(key+" USD value instead of percentage",ApiValue.IsVisible && !Nodes<QuotaDial>(ApiPanel).Any());
            Check(key+" no unnecessary animation",DetailsPopup.PopupAnimation==PopupAnimation.None);
            Check(key+" high contrast footer", Contrast((Brush)Application.Current.Resources["ChipBrush"],Palette.Muted)>=4.5);
            Api(-999999999.99m,"ok");await Layout();
            Save(DetailsSurface,key+"-maximum",1.5);
            Check(key+" amount fits",ApiValue.TranslatePoint(new Point(ApiValue.ActualWidth,0),ApiPanel).X<ApiPanel.ActualWidth-88);
            SelectProvider(false);
            ApplySnapshot(normal with {Windows=new[]{main with{RemainingPercent=0}},PlanType="Enterprise / "+new string('A',90)});
            await Layout();Save(DetailsSurface,key+"-exhausted",1.5);Save(bar,key+"-low",2,true);
            Check(key+" zero value warning",Cards.Single().NumberBrush==Palette.Danger && DesktopNumber==Palette.Danger);
            Check(key+" long plan avoids controls",CloseButton.ActualWidth>=30 && RefreshButton.ActualWidth>=30 && CloseButton.TranslatePoint(new Point(CloseButton.ActualWidth,0),DetailsSurface).X <= PopupWidth);
            ApplySnapshot(normal with {Windows=new[]{main with {RemainingPercent=100}}});
            await Layout(); Save(MiniRoot,key+"-desktop-full",2,true);
            ApplySnapshot(normal with {Windows=new[]{main with {RemainingPercent=null,ResetAtUnix=null}}});
            await Layout();Save(DetailsSurface,key+"-unknown",1.5);
            Check(key+" unknown value not zero",Cards.Single().PercentText=="—" && Cards.Single().ResetDate=="" && !Nodes<QuotaDial>(QuotaItems).Single().IsVisible);
            ApplySnapshot(normal);
            Api(42.50m,"ok");
            SelectProvider(false);
            await Layout();
        }
        File.WriteAllText(Path.Combine(path,"contrast.json"),JsonSerializer.Serialize(contrast));
        ChangeTheme(false);bar.UseLightTheme=false;
        SelectProvider(false);
        ApplySnapshot(normal with {Windows=new[]{main with {RemainingPercent=0},main with{Id="codex:backup",RemainingPercent=0.5,Label="Другой лимит с очень длинным названием модели для проверки переноса текста", ResetAtUnix=null}}});
        await Layout();Save(DetailsSurface,"zero-and-fraction",1.5);
        Check("zero and fractional values",Cards[0].ProgressValue==0 && Cards[0].PercentText=="0%" && Cards[1].PercentText=="<1%" && Cards[1].CountdownText=="Время сброса не указано");
        Check("long names not clipped",DetailsSurface.ActualHeight>250 && CardsScroll.ScrollableWidth==0);
        ApplySnapshot(normal with {Windows=Enumerable.Range(0,16).Select(i=>main with{Id="codex:"+i,Label="Лимит "+i}).ToArray()});
        await Layout();
        Check("lots of windows scroll", CardsScroll.ScrollableHeight>0 && CardsScroll.ScrollableWidth==0);
        ApplySnapshot(normal);
        var saved=MiniPercentText;
        _refreshing=true;await Layout();
        Check("in-progress refresh does not clear the indicator",MiniPercentText==saved && !RefreshButton.IsEnabled && UpdateLabel=="Обновляем…");
        _refreshing=false;
        ApplySnapshot(normal with {Status="error",Message="Нет связи",Windows=Array.Empty<LimitWindow>()});
        await Layout();Save(DetailsSurface,"offline",1.5);
        Check("offline keeps old details with stale label only",MiniPercentText=="—" && Cards.Single().RemainingLabel=="было" && UpdateLabel.Contains("Снимок"));
        ApplySnapshot(normal with{Status="signed-out",Message="Войдите в Codex через ChatGPT.",Windows=Array.Empty<LimitWindow>(),CreditsText=null,PlanType=null});
        await Layout();Save(DetailsSurface,"signed-out",1.5);
        Check("sign-out clears previous user",MiniPercentText=="—" && Cards.Count==0 && SummaryVisibility==Visibility.Collapsed && Badge=="");
        ApplySnapshot(normal);await Layout();
        Check("Codex retry restores correct value",MiniPercentText=="58%" && UpdateLabel.StartsWith("Обновлено"));
        _now=DateTimeOffset.FromUnixTimeSeconds(reset);
        OnTestExpiry();
        void OnTestExpiry(){UpdateMiniPresentation(); foreach(var card in Cards)card.Tick(_now,false);}
        Check("expiry hides untrusted ring and mutes old details",MiniPercentText=="—" && Cards[0].RemainingLabel=="было" && Cards[0].ValueBrush==Palette.Muted);
        _now=now;
        ApplySnapshot(normal);
        SelectProvider(true);
        ApplyClaudeSnapshot(claude with {Status="not-applicable",Message="Проверьте вход в Claude Code.",Windows=Array.Empty<LimitWindow>(),PlanType=null,CreditsText=null});
        await Layout();Save(DetailsSurface,"claude-login",1.5);
        Check("Claude missing session",ClaudePercentText=="—" && MiniPercentText=="58%" && EmptyVisibility==Visibility.Visible && EmptyMessage.Contains("Claude"));
        ApplyClaudeSnapshot(claude);await Layout();
        Check("Claude recovers",ClaudePercentText=="73%" && Cards.Count==2);
        _balance=null;_sync=false;_needsLogin=false;_apiProblem=null;
        _showApi=true;await Layout();
        Check("new installation never fabricates money",ApiAmount=="—" && ConnectVisibility==Visibility.Visible);
        Save(DetailsSurface,"api-new",1.5);
        foreach(var (amt,level) in new[]{(-1.75m,"low"),(0m,"low"),(9.99m,"low"),(10m,"medium"),(30m,"medium"),(30.01m,"normal"),(99999.5m,"normal"),(12345678.99m,"normal")})
        {
            Api(amt,"ok");await Layout();
            Check("money "+amt,ApiLevel==level && ApiValue.Text==amt.ToString("$0.00;-$0.00;$0.00",CultureInfo.InvariantCulture) && SnapshotMark==Visibility.Collapsed);
            if(amt==0) Save(DetailsSurface,"api-empty",1.5);
            if(amt>10_000_000) Save(bar,"large-amount",2,true);
        }
        Api(37.51m,"ok");
        foreach(var error in new[]{"timeout","amount","login","org","closed"})
        {
            var prev=_balance;
            Api(null,error);await Layout();
            Check(error+" keeps a dated snapshot",_balance==prev && SnapshotMark==Visibility.Visible && ApiStamp.StartsWith("Снимок") && UpdatedLabel.Text==ApiStamp);
            Check(error+" proper action", (ConnectVisibility==Visibility.Visible)==(error is "login" or "org"));
            if(error=="org") Save(DetailsSurface,"api-wrong-org",1.5);
            if(error=="login") {
                Save(bar,"cached-amount",2,true);
                Check("stale ring is neutral", ((Button)bar.ApiAnchor).Tag==Palette.Muted && ApiLevel=="unknown");
                Check("stale balance is not highlighted",AmountBrush==Palette.Muted && BalanceLabel.Contains("Последний"));
            }
            Api(37.51m,"ok");await Layout();
            Check("recovered "+error,_apiProblem==null && !_needsLogin && ApiFresh && ApiAmount=="$37.51");
        }
        _balance=_balance! with{ObservedAt=now.AddMinutes(-11)};
        await Layout();
        Check("API age invalidates fresh flag",!ApiFresh && ApiStamp.StartsWith("Снимок") && SnapshotMark==Visibility.Visible);
        var file=Path.Combine(path,"cache-test.json");
        foreach(var bad in new[]{"{}", "not json",new string('x',2050),
          JsonSerializer.Serialize(new{Organization="Example Labs",ObservedAt=now,Connected=true}),
          JsonSerializer.Serialize(_balance with{Dollars=11.276m}),JsonSerializer.Serialize(_balance with {Organization="Wrong organization"}),JsonSerializer.Serialize(_balance with{ObservedAt=now.AddMinutes(15)})})
        {File.WriteAllText(file,bad); Check("invalid cache #"+bad.Length,ApiBalance.LoadFrom(file)==null);}
        File.WriteAllText(file,JsonSerializer.Serialize(_balance));
        Check("valid snapshot roundtrip",ApiBalance.LoadFrom(file)==_balance);
        File.Delete(file);
        Check("missing cache",ApiBalance.LoadFrom(file)==null);
        _taskbarRequested=false;
        frame.Children.Clear(); host.Close(); DetailsPopup.Child=DetailsSurface;
    }
}
