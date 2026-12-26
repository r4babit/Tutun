using System.Text;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using Tutun.Core;
using static Tutun.App.UI;

namespace Tutun.App;

/// Правая панель: «Самый быстрый», «Избранное», подписки → страны по алфавиту → серверы.
/// В основном окне выбор до подключения не запускает VPN.
public sealed class ServerList
{
    readonly MainWindow owner;
    readonly SubscriptionReorder reorder;
    readonly AppModel m = AppModel.Shared;
    readonly StackPanel list = new() { Margin = new Thickness(10, 12, 14, 12) };
    readonly HashSet<string> expanded = new();
    /// Что раскрыли/свернули последним — только это анимируем (0,18 с, ease-out), остальной список не дёргается.
    string? animKey;
    string signature = "";
    public FrameworkElement View { get; }

    public ServerList(MainWindow owner)
    {
        this.owner = owner;
        reorder = new SubscriptionReorder(list, m);
        View = Scroll(list);
    }

    string Signature()
    {
        var sb = new StringBuilder();
        sb.Append(m.Servers.Count).Append('|').Append(m.Hidden.Count).Append('|').Append(m.Testing).Append(m.SpeedTesting).Append(m.UpdatingSubs);
        sb.Append(m.Settings.AutoSelect).Append(m.Settings.SelectedCountry).Append(m.Settings.SelectedServerID).Append(string.Join(",", m.Settings.FavoriteCountries));
        sb.Append(m.IsConnected).Append(m.CurrentServer?.Id).Append(string.Join(",", expanded));
        sb.Append(UiPrefs.Current.FavoritesCollapsed).Append(UiPrefs.Current.ManualListMode).Append(UiPrefs.Current.ManualListSort);
        foreach (var s in m.Subscriptions) sb.Append(s.ListMode).Append(s.ListSort).Append(s.Id).Append(s.Name).Append(s.Collapsed).Append(s.Enabled);
        foreach (var (k, v) in m.Pings) sb.Append(k).Append(v);
        foreach (var s in m.Servers) if (s.Favorite) sb.Append(s.Id);
        foreach (var (k, v) in m.Speeds) sb.Append(k).Append((int)v);
        sb.Append(string.Join(",", m.Settings.ServerRenames.Values)).Append(string.Join(",", m.CollapsedGroups));
        return sb.ToString();
    }

    public void Rebuild(bool force = false)
    {
        var sig = Signature();
        if (!force && sig == signature) return;
        signature = sig;
        list.Children.Clear();
        if (m.DaemonReachable && !m.DaemonOutdated && !m.Status.EmergencyBlock && m.Servers.Count > 0)
        {
            var hint = T(m.IsConnected ? "Для смены сервера потребуется подтверждение." : "Выберите сервер и нажмите «Подключить».", 12, color: "Text3", wrap: true);
            hint.Margin = new Thickness(10, 2, 8, 10);
            list.Children.Add(hint);
        }
        list.Children.Add(FastestRow());

        var favCountries = m.FavoriteCountryList;
        var favServers = m.FavoriteServerList;
        if (favCountries.Count > 0 || favServers.Count > 0)
        {
            var prefs = UiPrefs.Current;
            var h = H(8, Chevron("chevron.right", 10, prefs.FavoritesCollapsed ? 0 : 90, "favorites"),
                Icon("star.fill", 13, "Busy"), T("Избранное", 13, FontWeights.SemiBold),
                CountBadge(favCountries.Count + favServers.Count));
            h.Margin = new Thickness(10, 10, 0, 8);
            list.Children.Add(Flat(h, () => { prefs.FavoritesCollapsed = !prefs.FavoritesCollapsed; prefs.Save(); m.NotifyChanged(); }));
            if (!prefs.FavoritesCollapsed)
            {
            foreach (var c in favCountries) AddCountry(c, "fav|" + c.Id);
            foreach (var s in favServers) list.Children.Add(ServerRow(s, bigBadge: true));
            }
        }

        var groups = m.ServerGroups;
        foreach (var g in groups)
        {
            var sub = m.Subscriptions.FirstOrDefault(s => s.Id == g.SubscriptionId);
            var mode = sub?.ListMode ?? UiPrefs.Current.ManualListMode;
            var sort = sub?.ListSort ?? UiPrefs.Current.ManualListSort;
            var ids = g.Countries.SelectMany(c => c.Servers).Select(s => s.Id).ToHashSet();
            var original = m.UsableServers.Where(s => ids.Contains(s.Id)).ToList();
            List<Server> Ordered(IEnumerable<Server> items) => sort switch {
                "provider" => items.ToList(),
                "ping" => items.OrderBy(s => m.Pings.TryGetValue(s.Id, out var ms) && ms >= 0 ? ms : int.MaxValue).ThenBy(m.CleanName).ToList(),
                _ => items.OrderBy(m.CleanName, StringComparer.CurrentCultureIgnoreCase).ToList()
            };
            list.Children.Add(GroupHeader(g, sub, mode, sort, original));
            if (!m.IsCollapsed(g))
            {
                var from = list.Children.Count;
                if (mode == "list") foreach (var server in Ordered(original)) list.Children.Add(ServerRow(server, true));
                else
                {
                    var countries = g.Countries.OrderBy(c => c.Id == "??");
                    countries = sort switch {
                        "count" => countries.ThenByDescending(c => c.Servers.Count),
                        "ping" => countries.ThenBy(c => c.BestPing ?? int.MaxValue),
                        "provider" => countries.ThenBy(c => original.FindIndex(s => (s.CountryCode ?? "??") == c.Id)),
                        _ => countries.ThenBy(c => c.Name, StringComparer.CurrentCultureIgnoreCase)
                    };
                    foreach (var c in countries)
                        AddCountry(c with { Servers = Ordered(original.Where(s => (s.CountryCode ?? "??") == c.Id)) }, g.Id + "|" + c.Id);
                }
                if (animKey == g.Id) for (int i = from; i < list.Children.Count; i++) FadeIn(list.Children[i]);
            }
        }
        if (groups.Count == 0)
        {
            var empty = V(8,
                Icon("network", 34, "Text3"),
                Centered(T("Серверов пока нет", 16, FontWeights.SemiBold)),
                Centered(T("Нажмите «Добавить» и вставьте ссылку на подписку", 13, color: "Text2", wrap: true)),
                Centered(Btn("Добавить подписку", () => owner.SetPanel(SidePanel.Add), primary: true)));
            empty.Margin = new Thickness(30, 50, 30, 0);
            list.Children.Add(empty);
        }
        animKey = null;
    }


    void FadeIn(UIElement e)
    {
        if (!Animations) return;
        var a = new System.Windows.Media.Animation.DoubleAnimation(0, 1, TimeSpan.FromSeconds(0.18))
        { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } };
        e.BeginAnimation(UIElement.OpacityProperty, a);
    }

    /// Шеврон с поворотом: у только что переключённого — плавный поворот на 90° (0,18 с, ease-out).
    Viewbox Chevron(string glyph, double size, double angle, string key)
    {
        var t = Icon(glyph, size, "Text2");
        Rotate(t, angle, key);
        return t;
    }

    void Rotate(FrameworkElement t, double angle, string key)
    {
        var rt = new RotateTransform(angle);
        t.RenderTransformOrigin = new Point(0.5, 0.5);
        t.RenderTransform = rt;
        if (animKey != key || !Animations) return;
        var from = angle == 0 ? (key.StartsWith("c|") ? 180 : 90) : 0;
        rt.BeginAnimation(RotateTransform.AngleProperty, new System.Windows.Media.Animation.DoubleAnimation(from, angle, TimeSpan.FromSeconds(0.18))
        { EasingFunction = new System.Windows.Media.Animation.CubicEase { EasingMode = System.Windows.Media.Animation.EasingMode.EaseOut } });
    }

    static FrameworkElement Centered(FrameworkElement e) { e.HorizontalAlignment = HorizontalAlignment.Center; if (e is TextBlock t) t.TextAlignment = TextAlignment.Center; return e; }

    static Border CountBadge(int n) => new() { Background = Hex("#2A3343"), CornerRadius = new CornerRadius(9),
        Padding = new Thickness(7, 1, 7, 2), Child = T(n.ToString(), 12, FontWeights.SemiBold, "Text2") };

    void Choose(string name, Func<bool, Task> apply, bool immediate = false)
    {
        if (m.Busy) return;
        if (m.IsConnected && !Dialogs.Confirm(owner, "Переключить VPN?", name, "Переключить")) return;
        _ = apply(immediate || m.IsConnected);
    }

    FrameworkElement FastestRow()
    {
        var sel = m.Settings.AutoSelect;
        var content = H(12, GlyphBadge("bolt.fill", 22), V(1, T("Самый быстрый", 15, sel ? FontWeights.SemiBold : FontWeights.Medium),
                                                         T("Tutun выберет сам и переключит при обрыве", 12, color: "Text3")));
        var b = Flat(content, () => Choose(L.T("Самый быстрый"), m.SelectFastest), null, new Thickness(12, 9, 12, 9));
        return Selected(b, sel);
    }

    static FrameworkElement Selected(Button b, bool sel)
    {
        if (!sel) return b;
        b.Background = B("Selected");
        return new Border { BorderBrush = Hex("#5A1FB58F"), BorderThickness = new Thickness(1), CornerRadius = new CornerRadius(10), Child = b };
    }

    FrameworkElement GroupHeader(ServerGroup g, Subscription? sub, string mode, string sort, List<Server> servers)
    {
        var open = !m.IsCollapsed(g);
        var count = CountBadge(g.Count);
        var chev = Chevron("chevron.right", 10, open ? 90 : 0, g.Id);
        var label = T(g.Title, 13, FontWeights.SemiBold);
        label.MaxWidth = 218;
        var title = H(8, chev, label, count);
        var toggle = Flat(title, () => { animKey = g.Id; m.ToggleCollapsed(g); }, null, new Thickness(4, 8, 4, 8));
        System.Windows.Automation.AutomationProperties.SetName(toggle, g.Title + " · " + L.T(open ? "Свернуть" : "Развернуть"));
        toggle.HorizontalContentAlignment = HorizontalAlignment.Left;
        var right = new StackPanel { Orientation = Orientation.Horizontal };
        Button ActionIcon(string symbol, string tip, Action action)
        {
            var button = Flat(PanelSymbols.Draw(symbol, 15), action, tip);
            System.Windows.Automation.AutomationProperties.SetName(button, L.T(tip));
            button.Width = 30; button.Height = 32; right.Children.Add(button); return button;
        }
        if (sub != null) ActionIcon("arrow.clockwise", "Обновить подписку", () => _ = m.Update(sub.Id)).IsEnabled = !m.UpdatingSubs;
        ActionIcon("speedometer", "Проверить задержку", () => _ = m.PingServers(servers)).IsEnabled = !m.Testing && m.SpeedTesting == null;
        Button? layout = null;
        layout = ActionIcon("arrow.up.arrow.down", "Вид и сортировка", () =>
        {
            var menu = new ContextMenu { Placement = System.Windows.Controls.Primitives.PlacementMode.Bottom,
                HorizontalOffset = -192, VerticalOffset = 5 };
            void Heading(string text)
            {
                var caption = T(text, 12, FontWeights.SemiBold, "Text2");
                caption.Margin = new Thickness(0, 1, 0, 0);
                menu.Items.Add(new MenuItem { Header = caption, IsEnabled = false, Focusable = false });
            }
            void Option(string label, string newMode, string newSort, bool selected)
            {
                var item = new MenuItem { Header = L.T(label), IsChecked = selected };
                item.Click += (_, _) =>
                {
                    if (sub != null && m.Subscriptions.FirstOrDefault(x => x.Id == sub.Id) is { } current)
                    { current.ListMode = newMode; current.ListSort = newSort; m.ScheduleSave(); }
                    else if (sub == null)
                    { UiPrefs.Current.ManualListMode = newMode; UiPrefs.Current.ManualListSort = newSort; UiPrefs.Current.Save(); }
                    m.NotifyChanged();
                };
                menu.Items.Add(item);
            }
            Heading("Вид списка");
            Option("По странам", "countries", sort, mode != "list");
            Option("Списком", "list", sort == "count" ? "name" : sort, mode == "list");
            menu.Items.Add(new Separator { Style = S("MenuDivider") });
            Heading("Сортировка");
            foreach (var (key, label) in new[] { ("name","По имени"), ("count","По числу серверов"), ("ping","По задержке"), ("provider","Как у провайдера") })
                if (key != "count" || mode != "list") Option(label, mode, key, sort == key);
            menu.PlacementTarget = layout; menu.IsOpen = true;
        });
        if (sub != null) ActionIcon("info.circle", "Информация о подписке", () => SubscriptionInfo.Show(owner, sub.Id));
        var row = Row(toggle, right);
        var card = Card(row, 9, new Thickness(6, 0, 4, 0), line: false);
        card.Margin = new Thickness(0, 10, 0, 2);
        reorder.Register(toggle, card, g.Id, sub != null);
        return card;
    }

    void AddCountry(Country c, string key)
    {
        var open = expanded.Contains(key);
        list.Children.Add(CountryRow(c, open, () => { animKey = "c|" + c.Id; if (!expanded.Remove(key)) expanded.Add(key); Rebuild(force: true); }));
        if (!open) return;
        foreach (var s in c.Servers)
        {
            var row = ServerRow(s, bigBadge: false);
            if (animKey == "c|" + c.Id) FadeIn(row);
            list.Children.Add(row);
        }
    }

    FrameworkElement CountryRow(Country c, bool open, Action toggle)
    {
        var sel = !m.Settings.AutoSelect && m.Settings.SelectedCountry == c.Id;
        var here = m.IsConnected && m.CurrentServer?.CountryCode == c.Id;
        var text = V(1, T(c.Name, 15, sel || here ? FontWeights.SemiBold : FontWeights.Medium),
                        T(Format.ServersWord(c.Servers.Count) + (here ? " · " + L.T("сейчас здесь") : ""), 12, color: "Text3"));
        var main = Flat(Leading(c.Id == "??" ? GlyphBadge("network", 21, "Text2") : CountryBadge(c.Id, 21), text, 12), () => Choose(c.Name, now => m.SelectCountry(c.Id, now)),
                        null, new Thickness(12, 8, 0, 8));
        main.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var star = Star(m.IsFavoriteCountry(c.Id), () => m.ToggleFavoriteCountry(c.Id));
        var chevron = IconButton("chevron.down", toggle, open ? "Скрыть серверы" : "Показать серверы страны", 11);
        chevron.Width = 34; chevron.Height = 42;
        if (chevron.Content is FrameworkElement ct) Rotate(ct, open ? 180 : 0, "c|" + c.Id);
        var row = Row(main, Latency(c.BestPing), star, chevron);
        return Wrap(row, sel, sel);
    }

    FrameworkElement ServerRow(Server s, bool bigBadge)
    {
        var sel = !m.Settings.AutoSelect && m.Settings.SelectedCountry == null && m.Settings.SelectedServerID == s.Id;
        var active = m.IsConnected && m.CurrentServer?.Id == s.Id;
        var nameLine = new DockPanel();
        if (active) nameLine.Children.Add(WithLeft(Chip("сейчас"), 6));
        if (m.SpeedTesting == s.Id) nameLine.Children.Add(WithLeft(T("скорость…", 11, color: "Text3"), 6));
        else if (m.Speeds.TryGetValue(s.Id, out var sp) && sp > 0) nameLine.Children.Add(WithLeft(T(Format.Mbps(sp), 11, color: "Text3"), 6));
        foreach (UIElement item in nameLine.Children) DockPanel.SetDock(item, Dock.Right);
        nameLine.Children.Add(T(m.CleanName(s), 14, sel || active ? FontWeights.SemiBold : FontWeights.Normal));
        var text = V(2, nameLine, T($"{s.Proto} · {s.Transport}", 12, color: "Text3"));
        UIElement badge = s.CountryCode is { } cc ? CountryBadge(cc, bigBadge ? 21 : 16) : GlyphBadge("network", bigBadge ? 21 : 16, "Text2");
        if (badge is FrameworkElement fb) { fb.Width = 30; fb.HorizontalAlignment = HorizontalAlignment.Center; }
        var main = Flat(Leading(new Border { Width = 30, Child = badge }, text, 10), () => Choose(m.DisplayName(s), now => m.Select(s, now)), null, new Thickness(12, 6, 0, 6));
        main.HorizontalContentAlignment = HorizontalAlignment.Stretch;
        var row = Row(main, Latency(m.Pings.TryGetValue(s.Id, out var p) ? p : null), Star(s.Favorite, () => m.ToggleFavorite(s)), new Border { Width = 34 });
        var w = Wrap(row, sel || active, sel);
        var items = new List<(string?, Action?)> { ("Подключиться", () => Connect(s)) };
        if (s.CountryCode is { } code) items.Add((L.F("Самый быстрый в стране «%@»", Loc.Country(code)), () => Choose(Loc.Country(code), now => m.SelectCountry(code, now), true)));
        items.AddRange([
            ("Проверить задержку", () => _ = m.PingOne(s)),
            ("Тест скорости", () => _ = m.SpeedTest(s)),
            (null, null),
            (s.Favorite ? "Убрать из избранного" : "В избранное", () => m.ToggleFavorite(s)),
            ("Изменить…", () => ServerEditor.Show(owner, s)),
            ("Переименовать…", () => { if (Prompt(owner, "Имя сервера", m.DisplayName(s)) is { } n) m.Rename(s, n); }),
            ("Скопировать ссылку", () => { if (s.RawLink != null) Clipboard.SetText(s.RawLink); else m.Message = "У сервера нет исходной ссылки"; }),
            ("Показать QR-код", () => { if (s.RawLink != null) QR.Show(owner, m.DisplayName(s), s.RawLink); else m.Message = "У сервера нет исходной ссылки"; }),
            ("Скопировать JSON", () => { Clipboard.SetText(Json.ToJSON(s.Outbound, pretty: true)); m.Message = "JSON сервера скопирован"; }),
            (null, null),
            (s.SubscriptionID == null ? "Удалить" : "Скрыть", () =>
            {
                if (s.SubscriptionID != null || Dialogs.Confirm(owner, "Удалить сервер?", m.DisplayName(s), "Удалить", true))
                    m.Remove(s);
            }),
        ]);
        w.ContextMenu = Menu(items.ToArray());
        return w;
    }

    void Connect(Server s) => Choose(m.DisplayName(s), now => m.Select(s, now), true);

    static FrameworkElement WithLeft(FrameworkElement e, double l) { e.Margin = new Thickness(l, 0, 0, 0); return e; }

    static Border Wrap(UIElement row, bool fill, bool outline) => new()
    {
        Child = row, CornerRadius = new CornerRadius(10), Background = fill ? B("Selected") : Brushes.Transparent,
        BorderBrush = outline ? Hex("#5A1FB58F") : Brushes.Transparent, BorderThickness = new Thickness(1), Margin = new Thickness(0, 1, 0, 1),
    };

    static Button Star(bool on, Action toggle)
    {
        var b = Flat(Icon(on ? "star.fill" : "star", 13, on ? "Busy" : "Text3"), toggle, on ? "Убрать из избранного" : "В избранное — будет вверху списка");
        b.Width = 28; b.Height = 30;
        return b;
    }
}
