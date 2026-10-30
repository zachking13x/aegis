using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using Aegis.Core.Memory;
using Aegis.Core.Wall;

namespace Aegis.App.Views;

/// <summary>
/// The cockpit's WALL tab: click to put a scene or an ambient style on the projector instead of remembering the
/// phrase. Same state and taste as the voice commands (WallDeck + the wall_taste table), so "I like this one" said
/// out loud shows up here as a favorite and a ♥ here makes a style come up more on its own.
/// Scene tiles preview with the first search hit's YouTube thumbnail; clicking plays that search.
/// </summary>
public partial class WallView : UserControl
{
    /// <summary>Scenes picked for the household's taste: fire + cozy, nature, Harry Potter / Lord of the Rings, books,
    /// LEDs, and his wife's favorites (ACOTAR, Fourth Wing).</summary>
    private static readonly (string Group, (string Title, string Query)[] Scenes)[] Picks =
    [
        ("Cozy & fire", [("Fireplace cabin", "cozy cabin fireplace ambience"), ("Snowy cabin", "snowy cabin fireplace ambience"),
                         ("Campfire under the stars", "campfire night stars ambience"), ("Rainy cabin", "rainy cabin night ambience")]),
        ("Nature", [("Rainy forest", "rainy forest ambience"), ("Autumn forest", "autumn forest walk ambience"),
                    ("Mountain lake", "mountain lake scenery ambience"), ("Northern lights", "northern lights night sky ambience")]),
        ("Hogwarts", [("Gryffindor common room", "hogwarts gryffindor common room ambience"),
                      ("Hufflepuff common room", "hogwarts hufflepuff common room ambience"),
                      ("The Great Hall", "hogwarts great hall ambience"), ("Hogwarts castle", "hogwarts castle exterior ambience"),
                      ("Hogwarts library", "hogwarts library ambience")]),
        ("Middle-earth", [("The Shire", "the shire hobbiton ambience"), ("Bag End", "bag end ambience"),
                          ("Rivendell", "rivendell elven ambience"), ("Lothlórien", "lothlorien elven forest ambience"),
                          ("Rohan · Edoras", "edoras rohan ambience"), ("Minas Tirith", "minas tirith gondor ambience")]),
        ("ACOTAR & Fourth Wing", [("Velaris", "velaris acotar ambience"), ("The Night Court", "night court acotar ambience"),
                                  ("The Spring Court", "spring court acotar ambience"),
                                  ("Basgiath War College", "basgiath war college fourth wing ambience"),
                                  ("Dragon riders", "fourth wing dragon rider ambience")]),
        ("Books", [("Old library in the rain", "old library rain ambience"), ("Rainy bookshop", "cozy bookshop rain ambience"),
                   ("Reading nook", "cozy reading nook fireplace ambience")]),
        ("LEDs & neon", [("Neon city at night", "neon city night rain ambience"), ("Synthwave", "synthwave neon retro ambience"),
                         ("LED room", "rgb led gaming room ambience")]),
    ];

    // Preview results are kept on disk: searching ~25 scenes every time the tab opened got throttled by YouTube and
    // left tiles blank. Now only scenes with no saved preview are searched.
    private static readonly Dictionary<string, IReadOnlyList<string>> Found = LoadPreviews();
    private static string PreviewFile => System.IO.Path.Combine(Aegis.Core.AegisPaths.DataDir, "wall-previews.json");

    private static Dictionary<string, IReadOnlyList<string>> LoadPreviews()
    {
        try
        {
            var saved = System.Text.Json.JsonSerializer.Deserialize<Dictionary<string, List<string>>>(System.IO.File.ReadAllText(PreviewFile));
            if (saved is not null)
                return new(saved.Where(kv => kv.Value.Count > 0).ToDictionary(kv => kv.Key, kv => (IReadOnlyList<string>)kv.Value), StringComparer.OrdinalIgnoreCase);
        }
        catch { /* first run, or a damaged file — just search again */ }
        return new(StringComparer.OrdinalIgnoreCase);
    }

    private static void SavePreviews()
    {
        try { System.IO.File.WriteAllText(PreviewFile, System.Text.Json.JsonSerializer.Serialize(Found)); }
        catch { /* a cache — losing it only costs a re-search */ }
    }
    private static readonly SemaphoreSlim Fetch = new(2, 2);   // gentle: a burst of ~25 searches got throttled

    private AegisServices? _s;
    private Func<string, bool, Task<IReadOnlyList<string>>>? _search;   // (query, rank by brightness)
    private bool _visible;

    public WallView()
    {
        InitializeComponent();
        DeckUi.TrackAll(TitleText, SubtitleText);
        IsVisibleChanged += (_, _) => { _visible = IsVisible; if (_visible) Refresh(); };
    }

    public void Bind(AegisServices services, Func<string, bool, Task<IReadOnlyList<string>>> search)
    {
        _s = services; _search = search;
        // Voice changes (a like, a new scene) show up here live while the tab is open.
        services.Wall.Changed += () => Dispatcher.BeginInvoke(() => { if (_visible) RefreshNow(); });
    }

    public void Refresh()
    {
        if (_s is null) return;
        Body.Children.Clear();
        Body.Children.Add(NowCard());
        Body.Children.Add(FavoritesCard());
        foreach (var (group, scenes) in Picks) Body.Children.Add(SceneGroupCard(group, scenes));
        Body.Children.Add(AmbientCard());
        Body.Children.Add(BannedCard());
    }

    // Only the "now showing" card changes on most deck updates — don't rebuild (and re-fetch) every tile.
    private Border? _now;
    private void RefreshNow()
    {
        if (_now is null || Body.Children.IndexOf(_now) < 0) return;
        var i = Body.Children.IndexOf(_now);
        Body.Children.RemoveAt(i);
        Body.Children.Insert(i, NowCard());
    }

    // ---- what's up now + mute ----
    private Border NowCard()
    {
        var deck = _s!.Wall;
        var showing = deck.Scene switch
        {
            WallScene.Scenery when deck.Scenery is { } sc => $"Scenery — {sc.Query}",
            WallScene.Ambient => $"Ambient — {AmbientStyles.Label(deck.AmbientStyle)}",
            var s => WallScenes.Label(s),
        };
        var body = new StackPanel();
        body.Children.Add(Head("", "Now on the wall"));
        var row = new Grid();
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = showing, Foreground = DeckUi.Text, FontFamily = DeckUi.SerifFont, FontSize = 17, VerticalAlignment = VerticalAlignment.Center });
        var buttons = new StackPanel { Orientation = Orientation.Horizontal };
        if (deck.Scenery is not null) buttons.Children.Add(Btn("Stop scenery", () => deck.StopScenery()));
        buttons.Children.Add(Btn("Wall on auto", () => deck.SetScene(null)));
        Grid.SetColumn(buttons, 1);
        row.Children.Add(buttons);
        body.Children.Add(row);

        body.Children.Add(new Border { Height = 1, Background = DeckUi.Line, Margin = new Thickness(0, 14, 0, 12) });
        var mute = new Grid();
        mute.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        mute.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        mute.Children.Add(Labels("Scenery plays muted", "so it doesn't fight your music — stays that way for every scene"));
        var sw = new ToggleButton { Style = (Style)FindResource("DeckSwitch"), IsChecked = deck.SceneryMuted, VerticalAlignment = VerticalAlignment.Center };
        sw.Click += (_, _) =>
        {
            deck.SetSceneryMuted(sw.IsChecked == true);
            _s.Memory.SetPreference(WallCommands.SceneryMutedPref, sw.IsChecked == true ? "true" : "false");
        };
        Grid.SetColumn(sw, 1);
        mute.Children.Add(sw);
        body.Children.Add(mute);

        body.Children.Add(new Border { Height = 1, Background = DeckUi.Line, Margin = new Thickness(0, 12, 0, 12) });
        var bright = new Grid();
        bright.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        bright.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(260) });
        bright.Children.Add(Labels("Scenery brightness", $"lifts dark scenes on the projector — now {deck.SceneryBrightness:0.##}× (or say \"make it brighter\")"));
        var slider = new Slider
        {
            Style = (Style)FindResource("DeckSlider"), Minimum = WallDeck.MinBrightness, Maximum = WallDeck.MaxBrightness,
            Value = deck.SceneryBrightness, VerticalAlignment = VerticalAlignment.Center, SmallChange = 0.05, LargeChange = 0.15,
        };
        // Apply on release (not every tick): a change rebuilds this card, which would yank the slider mid-drag.
        void Apply()
        {
            var b = deck.SetSceneryBrightness(slider.Value);
            _s.Memory.SetPreference(WallCommands.SceneryBrightnessPref, b.ToString(System.Globalization.CultureInfo.InvariantCulture));
        }
        slider.PreviewMouseLeftButtonUp += (_, _) => Apply();
        slider.KeyUp += (_, _) => Apply();
        Grid.SetColumn(slider, 1);
        bright.Children.Add(slider);
        body.Children.Add(bright);
        return _now = Card(body);
    }

    // ---- favorites (from "I like this one" or the ♥ here) ----
    private Border FavoritesCard()
    {
        var favs = _s!.Memory.WallTastes("scene", 1);
        var body = new StackPanel();
        body.Children.Add(Head("", "Your favorite scenes"));
        if (favs.Count == 0)
        {
            body.Children.Add(Hint("Nothing saved yet — hit ♥ on a scene below, or say \"I like this one\" while a scene's playing."));
            return Card(body);
        }
        var wrap = new WrapPanel();
        foreach (var f in favs)
        {
            var id = f.Id;
            wrap.Children.Add(Tile(f.Label ?? "Favorite", id, play: () => PlayIds(f.Label ?? "favorite", [id]),
                extra: ("Remove", () => { _s.Memory.SetWallTaste("scene", id, 0); Refresh(); })));
        }
        body.Children.Add(wrap);
        return Card(body);
    }

    // ---- scenes picked for his taste ----
    private Border SceneGroupCard(string group, (string Title, string Query)[] scenes)
    {
        var body = new StackPanel();
        body.Children.Add(Head("", group));
        var wrap = new WrapPanel();
        foreach (var (title, query) in scenes)
        {
            var t = Tile(title, Found.TryGetValue(query, out var ids) && ids.Count > 0 ? ids[0] : null, play: () => PlayQuery(title, query),
                extra: ("♥", () => LikeFirst(title, query)));
            wrap.Children.Add(t);
            if (!Found.ContainsKey(query)) _ = LoadPreview(query, t);
        }
        body.Children.Add(wrap);
        return Card(body);
    }

    private async Task LoadPreview(string query, Border tile)
    {
        if (_search is null) return;
        // One retry after a pause: a throttled burst left tiles blank. Only a real result is cached — a failure
        // used to be cached as "no results", so that tile stayed blank for the whole session.
        for (var attempt = 0; attempt < 3 && !Found.ContainsKey(query); attempt++)
        {
            if (attempt > 0) await Task.Delay(attempt * 4000);
            await Fetch.WaitAsync();
            try
            {
                var ids = await _search(query, false);
                if (ids.Count > 0) { Found[query] = ids; SavePreviews(); }
            }
            catch { /* offline / throttled: retry once, then the tile still works on click */ }
            finally { Fetch.Release(); }
        }
        if (Found.TryGetValue(query, out var found) && found.Count > 0 && tile.Tag is Image img) img.Source = Thumb(found[0]);
    }

    private async void PlayQuery(string title, string query)
    {
        if (_search is null) return;
        StatusText.Text = $"Finding {title}…";
        try
        {
            // Playing gets a fresh, brightness-ranked search (previews skip the ranking to stay light).
            var ids = await _search(query, true);
            if (ids.Count == 0 && Found.TryGetValue(query, out var have)) ids = have;
            var never = _s!.Memory.WallDislikes("scene");
            var playable = ids.Where(i => !never.Contains(i)).ToList();
            if (playable.Count == 0) { StatusText.Text = $"Couldn't find a {title} scene."; return; }
            PlayIds(title, playable);
        }
        catch (Exception ex) { StatusText.Text = $"Search failed: {ex.Message}"; }
    }

    private async void LikeFirst(string title, string query)
    {
        if (_search is null) return;
        try
        {
            // ♥ saves the video the tile is SHOWING (the preview's first result).
            var ids = Found.TryGetValue(query, out var have) && have.Count > 0 ? have : await _search(query, false);
            if (ids.Count == 0) return;
            _s!.Memory.SetWallTaste("scene", ids[0], 1, title);
            StatusText.Text = $"Saved {title} to your favorites.";
            Refresh();
        }
        catch { }
    }

    private void PlayIds(string label, IReadOnlyList<string> ids)
    {
        _s!.WallOnRequested?.Invoke();
        _s.Wall.SetScenery(label, ids);
        StatusText.Text = $"{label} is on the wall.";
    }

    // ---- ambient art ----
    private static readonly Dictionary<string, (string A, string B)> StyleColors = new()
    {
        ["flow"] = ("#0E3B26", "#45D483"), ["aurora"] = ("#0B2240", "#5BF0C8"), ["stars"] = ("#05080F", "#9FB8FF"),
        ["waves"] = ("#06202A", "#4FB6D9"), ["embers"] = ("#2A0C02", "#F07A2A"),
    };

    private Border AmbientCard()
    {
        var deck = _s!.Wall;
        var body = new StackPanel();
        body.Children.Add(Head("", "Ambient art"));
        body.Children.Add(Hint("Moving art that pulses with your music. ♥ = comes up more when it rotates; ⊘ = never again."));
        var wrap = new WrapPanel { Margin = new Thickness(0, 10, 0, 0) };
        foreach (var style in AmbientStyles.All)
        {
            var s = style;
            var liked = deck.AmbientLiked.Contains(s);
            var banned = deck.AmbientDisliked.Contains(s);
            var (a, b) = StyleColors.GetValueOrDefault(s, ("#09100C", "#45D483"));
            var swatch = new Border
            {
                Height = 70, CornerRadius = new CornerRadius(10), Opacity = banned ? 0.35 : 1,
                Background = new LinearGradientBrush((Color)ColorConverter.ConvertFromString(a), (Color)ColorConverter.ConvertFromString(b), 30),
            };
            var label = (deck.Scene == WallScene.Ambient && deck.AmbientStyle == s ? "▶ " : "") + AmbientStyles.Label(s)
                        + (liked ? "  ♥" : "") + (banned ? "  ⊘" : "");
            var stack = new StackPanel();
            stack.Children.Add(swatch);
            stack.Children.Add(new TextBlock { Text = label, Foreground = banned ? DeckUi.Faint : DeckUi.Text, FontFamily = DeckUi.LabelFont, FontSize = 13, Margin = new Thickness(2, 8, 0, 6) });
            var actions = new StackPanel { Orientation = Orientation.Horizontal };
            actions.Children.Add(Small(liked ? "♥ Liked" : "♥", () => Taste(s, liked ? 0 : 1)));
            actions.Children.Add(Small(banned ? "Unban" : "⊘", () => Taste(s, banned ? 0 : -1)));
            stack.Children.Add(actions);
            var cell = Clickable(new Border { Width = 170, Margin = new Thickness(0, 0, 12, 12), Child = stack }, () =>
            {
                _s.WallOnRequested?.Invoke();
                deck.SetScene(WallScene.Ambient);
                deck.SetAmbientStyle(s);
                StatusText.Text = $"Ambient: {AmbientStyles.Label(s)}.";
                Refresh();
            });
            wrap.Children.Add(cell);
        }
        body.Children.Add(wrap);
        return Card(body);
    }

    private void Taste(string style, int verdict)
    {
        var deck = _s!.Wall;
        _s.Memory.SetWallTaste("ambient", style, verdict);
        deck.AmbientLiked.Remove(style); deck.AmbientDisliked.Remove(style);
        if (verdict > 0) deck.AmbientLiked.Add(style);
        if (verdict < 0) { deck.AmbientDisliked.Add(style); if (deck.AmbientStyle == style) deck.NextAmbient(); }
        Refresh();
    }

    // ---- banned scenes (so a "never show this again" can be undone) ----
    private Border BannedCard()
    {
        var banned = _s!.Memory.WallTastes("scene", -1);
        var body = new StackPanel();
        body.Children.Add(Head("", $"Banned scenes ({banned.Count})"));
        if (banned.Count == 0) { body.Children.Add(Hint("None. Say \"never show this one again\" while a scene's up to ban it.")); return Card(body); }
        var wrap = new WrapPanel();
        foreach (var b in banned)
        {
            var id = b.Id;
            wrap.Children.Add(Tile(b.Label ?? "Banned", id, play: null, extra: ("Unban", () => { _s.Memory.SetWallTaste("scene", id, 0); Refresh(); }), dim: true));
        }
        body.Children.Add(wrap);
        return Card(body);
    }

    // ---- building blocks ----
    private static BitmapImage Thumb(string id)
    {
        var bmp = new BitmapImage();
        bmp.BeginInit();
        bmp.UriSource = new Uri($"https://i.ytimg.com/vi/{Uri.EscapeDataString(id)}/hqdefault.jpg");
        bmp.DecodePixelWidth = 360;
        bmp.CacheOption = BitmapCacheOption.OnLoad;
        bmp.EndInit();
        return bmp;
    }

    /// <summary>A 16:9 thumbnail tile. The Image rides in Tag so a late-arriving preview can be set on it.</summary>
    private Border Tile(string title, string? id, Action? play, (string Text, Action Do)? extra = null, bool dim = false)
    {
        var img = new Image { Stretch = Stretch.UniformToFill, Source = id is null ? null : Thumb(id) };
        var frame = new Border
        {
            Height = 112, CornerRadius = new CornerRadius(10), ClipToBounds = true, Background = DeckUi.Well,
            BorderBrush = DeckUi.CardBorder, BorderThickness = new Thickness(1), Opacity = dim ? 0.45 : 1,
            Child = new Grid { Children = { img } },
        };
        frame.Clip = new RectangleGeometry(new Rect(0, 0, 200, 112), 10, 10);
        var stack = new StackPanel();
        stack.Children.Add(frame);
        var row = new Grid { Margin = new Thickness(2, 8, 0, 0) };
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = new GridLength(1, GridUnitType.Star) });
        row.ColumnDefinitions.Add(new ColumnDefinition { Width = GridLength.Auto });
        row.Children.Add(new TextBlock { Text = title, Foreground = dim ? DeckUi.Faint : DeckUi.Text, FontFamily = DeckUi.LabelFont, FontSize = 13, TextTrimming = TextTrimming.CharacterEllipsis, VerticalAlignment = VerticalAlignment.Center });
        if (extra is { } x)
        {
            var b = Small(x.Text, x.Do);
            Grid.SetColumn(b, 1);
            row.Children.Add(b);
        }
        stack.Children.Add(row);
        var tile = new Border { Width = 200, Margin = new Thickness(0, 0, 14, 14), Child = stack, Tag = img, ToolTip = play is null ? null : $"Put {title} on the wall" };
        return play is null ? tile : Clickable(tile, play);
    }

    private static Border Clickable(Border b, Action onClick)
    {
        b.Cursor = Cursors.Hand;
        b.Background = Brushes.Transparent;   // hit-testable across the whole tile
        b.MouseLeftButtonUp += (_, e) => { if (e.OriginalSource is not DependencyObject d || FindButton(d) is null) onClick(); };
        return b;
    }

    // A click on a tile's own small button shouldn't ALSO play the tile.
    private static Button? FindButton(DependencyObject d)
    {
        for (var cur = d; cur is not null; cur = VisualTreeHelper.GetParent(cur))
            if (cur is Button btn) return btn;
        return null;
    }

    private Button Small(string text, Action onClick)
    {
        var b = new Button { Style = (Style)FindResource("DeckButton"), Content = text, Padding = new Thickness(10, 0, 10, 0), Height = 28, MinWidth = 0, Margin = new Thickness(0, 0, 6, 0), FontSize = 12 };
        b.Click += (_, e) => { e.Handled = true; Run(onClick); };
        return b;
    }

    private Button Btn(string text, Action onClick)
    {
        var b = new Button { Style = (Style)FindResource("DeckButton"), Content = text, Margin = new Thickness(8, 0, 0, 0) };
        b.Click += (_, _) => { Run(onClick); Refresh(); };
        return b;
    }

    private void Run(Action act)
    {
        try { act(); }
        catch (Exception ex) { StatusText.Text = $"That didn't work: {ex.Message}"; }
    }

    private static StackPanel Head(string icon, string title)
    {
        var head = new StackPanel { Orientation = Orientation.Horizontal, Margin = new Thickness(0, 0, 0, 12) };
        head.Children.Add(new TextBlock { Text = icon, FontFamily = DeckUi.Icons, Foreground = DeckUi.Green, FontSize = 15, VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 12, 0) });
        head.Children.Add(DeckUi.Label(title, DeckUi.TitleText, 12.5));
        return head;
    }

    private static TextBlock Hint(string text) =>
        new() { Text = text, Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13, TextWrapping = TextWrapping.Wrap };

    private static StackPanel Labels(string name, string hint)
    {
        var sp = new StackPanel { VerticalAlignment = VerticalAlignment.Center, Margin = new Thickness(0, 0, 16, 0) };
        sp.Children.Add(new TextBlock { Text = name, Foreground = DeckUi.Text, FontFamily = DeckUi.SerifFont, FontSize = 15 });
        sp.Children.Add(new TextBlock { Text = hint, Foreground = DeckUi.Dim, FontFamily = DeckUi.SerifFont, FontSize = 13, TextWrapping = TextWrapping.Wrap, Margin = new Thickness(0, 2, 0, 0) });
        return sp;
    }

    private static Border Card(UIElement child) => new()
    {
        Background = DeckUi.Panel, BorderBrush = DeckUi.CardBorder, BorderThickness = new Thickness(1),
        CornerRadius = new CornerRadius(14), Padding = new Thickness(20, 18, 20, 8), Margin = new Thickness(0, 0, 12, 12),
        Child = child,
    };
}
