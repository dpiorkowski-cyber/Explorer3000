using Avalonia;
using Avalonia.Controls;
using Avalonia.Controls.Primitives;
using Avalonia.Controls.Templates;
using Avalonia.Data;
using Avalonia.Input;
using Avalonia.Interactivity;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Styling;
using Avalonia.VisualTree;
using Explorer3000.Linux.Services;
using Explorer3000.Models;
using Explorer3000.Services;
using AvPath = Avalonia.Controls.Shapes.Path;

namespace Explorer3000.Linux.Ui;

/// <summary>
/// Widok miniatur (faza 1.5, D5 i D6): siatka zamiast listy szczegółów, przełączana przyciskiem w nagłówku panelu
/// i zapamiętana dla folderu (Core <see cref="ViewPrefs"/>). Zaznaczenie żyje w liście (<see cref="_grid"/>) - akcje
/// panelu działają bez zmian, siatka je tylko pokazuje i przekazuje kliknięcia. Bez zaznaczania prostokątem;
/// zmiana nazwy w oknie. Avalonia nie ma panelu zawijającego z wirtualizacją - siatka tworzy kafelki dla wszystkich
/// elementów, a miniatury ładuje dopiero dla widocznych; w bardzo dużych folderach zostaje lista.
/// </summary>
public partial class FilePane
{
    /// <summary>Powyżej tylu elementów folder zostaje listą (kafelki bez wirtualizacji spowolniłyby okno).</summary>
    const int MaxThumbItems = 4000;

    ListBox _thumbs = null!;
    Button _viewButton = null!;
    TextBlock _viewIcon = null!;
    Slider _thumbSlider = null!;
    Border _gridHost = null!;
    bool _thumbMode;
    bool _syncingSelection;
    int _thumbPx = ViewPrefs.DefaultSize;
    bool _remoteThumbs;
    PointerPressedEventArgs? _thumbPress;
    Point _thumbPressPoint;
    bool _thumbDragCandidate;
    object? _thumbPendingSelectOnly;

    /// <summary>Rozmiar miniatur zmieniony w jednym panelu - pozostałe się dostosowują (rozmiar jest wspólny).</summary>
    public static event Action<FilePane, int>? ThumbSizeChanged;

    /// <summary>Przycisk lista / miniatury i suwak rozmiaru do nagłówka (prawa strona, przed „Szukaj”).</summary>
    void BuildThumbControls(Panel right)
    {
        _viewIcon = Look.Symbol(Look.Sym.Grid);
        _viewButton = new Button { Content = _viewIcon, Padding = new Thickness(7, 5), Margin = new Thickness(0, 0, 2, 0), Background = Brushes.Transparent };
        _viewButton.Click += (_, _) => ToggleThumbs();
        _thumbSlider = new Slider
        {
            Minimum = ViewPrefs.MinSize,
            Maximum = ViewPrefs.MaxSize,
            Width = 90,
            Margin = new Thickness(0, 0, 6, 0),
            VerticalAlignment = VerticalAlignment.Center,
            IsVisible = false,
            SmallChange = 16,
            LargeChange = 32,
        };
        ToolTip.SetTip(_thumbSlider, L.T("Rozmiar miniatur (Ctrl+kółko myszy)"));
        _thumbPx = ViewPrefs.ClampSize(App.Config?.ThumbSize ?? ViewPrefs.DefaultSize);
        _thumbSlider.Value = _thumbPx;
        _thumbSlider.PropertyChanged += (_, e) =>
        {
            if (e.Property == RangeBase.ValueProperty) SetThumbSize((int)Math.Round(_thumbSlider.Value), save: true);
        };
        right.Children.Insert(0, _viewButton);
        right.Children.Insert(0, _thumbSlider);
        SizeChanged += (_, e) =>
        {
            if (Math.Abs(e.NewSize.Width - e.PreviousSize.Width) >= 1) UpdateViewButton();
        };
        ThumbSizeChanged += OnThumbSizeChanged;
        App.Hosts.Changed += ReloadAfterUnlock;
        DetachedFromVisualTree += (_, _) =>
        {
            ThumbSizeChanged -= OnThumbSizeChanged;
            App.Hosts.Changed -= ReloadAfterUnlock;
        };
        AttachedToVisualTree += (_, _) =>
        {
            ThumbSizeChanged -= OnThumbSizeChanged;
            ThumbSizeChanged += OnThumbSizeChanged;
            App.Hosts.Changed -= ReloadAfterUnlock;
            App.Hosts.Changed += ReloadAfterUnlock;
            ReloadAfterUnlock();
        };
    }

    /// <summary>Siatka miniatur w tym samym wierszu co lista.</summary>
    ListBox BuildThumbList(Border gridHost)
    {
        _gridHost = gridHost;
        _thumbs = new ListBox
        {
            SelectionMode = SelectionMode.Multiple,
            Background = Brushes.Transparent,
            BorderThickness = new Thickness(0),
            Margin = new Thickness(6, 0, 4, 4),
            IsVisible = false,
            // Bez tego klik w puste miejsce zostawiał klawiaturę w poprzednim panelu i Ctrl+V nie działało.
            Focusable = true,
            FocusAdorner = null,
            ItemsPanel = new FuncTemplate<Panel?>(() => new WrapPanel { Orientation = Orientation.Horizontal }),
            ItemTemplate = new FuncDataTemplate<FileItem>((_, _) => new ThumbTile(this), supportsRecycling: false),
        };
        ScrollViewer.SetHorizontalScrollBarVisibility(_thumbs, ScrollBarVisibility.Disabled);
        _thumbs.Styles.Add(new Style(x => x.OfType<ListBoxItem>())
        {
            Setters =
            {
                new Setter(TemplatedControl.PaddingProperty, new Thickness(0)),
                new Setter(Layoutable.MarginProperty, new Thickness(3)),
                new Setter(TemplatedControl.CornerRadiusProperty, new CornerRadius(6)),
                // Folder, do którego trafią przeciągane pliki: podświetlony jak wiersz listy.
                new Setter(TemplatedControl.BackgroundProperty, new Binding(nameof(FileItem.IsDropTarget)) { Converter = DropBackground }),
                new Setter(Visual.OpacityProperty, new MultiBinding
                {
                    Bindings = { new Binding(nameof(FileItem.IsCut)), new Binding(nameof(FileItem.IsHidden)) },
                    Converter = RowOpacity,
                }),
            },
        });
        _thumbs.SelectionChanged += Thumbs_SelectionChanged;
        _grid.SelectionChanged += (_, _) => SyncThumbsFromList();
        _thumbs.AddHandler(KeyDownEvent, Grid_KeyDown, RoutingStrategies.Tunnel); // strzałki, Home i End robi sama lista
        _thumbs.AddHandler(TextInputEvent, Grid_TextInput, RoutingStrategies.Tunnel);
        _thumbs.AddHandler(PointerPressedEvent, Thumbs_PointerPressed, RoutingStrategies.Tunnel);
        _thumbs.AddHandler(PointerMovedEvent, Thumbs_PointerMoved, RoutingStrategies.Tunnel);
        _thumbs.AddHandler(PointerReleasedEvent, Thumbs_PointerReleased, RoutingStrategies.Tunnel);
        _thumbs.AddHandler(PointerWheelChangedEvent, Thumbs_Wheel, RoutingStrategies.Tunnel);
        _thumbs.DoubleTapped += (_, e) =>
        {
            if (ThumbItem(e.Source) is { } item) OpenItem(item);
        };
        return _thumbs;
    }

    public bool ThumbMode => _thumbMode;
    internal int ThumbPixels => _thumbPx;
    internal bool RemoteThumbsOn => _remoteThumbs;

    /// <summary>Widok dla bieżącego folderu (po każdej nawigacji i wczytaniu).</summary>
    void ApplyViewMode()
    {
        var path = State.CurrentPath;
        bool thumbs = !IsPlace && !ColumnViewActive && ViewPrefs.Thumbs(Cfg, path) && _shown.Count <= MaxThumbItems;
        _remoteThumbs = IsRemote && ViewPrefs.RemoteThumbs(Cfg, path);
        // Wejście do folderu z innym widokiem chowa kontrolkę z fokusem: bez przeniesienia go klawisze (np. Backspace) milkną.
        bool refocus = thumbs != _thumbMode && (_thumbMode ? _thumbs : (Control)_grid).IsKeyboardFocusWithin;
        if (thumbs != _thumbMode)
        {
            _thumbMode = thumbs;
            if (_inlineItem != null) EndInlineRename(commit: true, refocus: false);
        }
        var source = thumbs ? _shown : null;
        if (!ReferenceEquals(_thumbs.ItemsSource, source))
        {
            SetThumbsSource(source);
            if (thumbs) SyncThumbsFromList();
        }
        UpdateViewHosts();
        UpdateViewButton();
        if (refocus) FocusList();
    }

    void UpdateViewHosts()
    {
        _gridHost.IsVisible = !_thumbMode;
        _thumbs.IsVisible = _thumbMode && _grid.IsVisible;
        UpdateColumnView();
    }

    void UpdateViewButton()
    {
        _viewIcon.Text = (_thumbMode ? Look.Sym.List : Look.Sym.Grid).ToString();
        ToolTip.SetTip(_viewButton, _thumbMode ? L.T("Lista szczegółów (zapamiętane dla tego folderu)") : L.T("Miniatury (zapamiętane dla tego folderu)"));
        _viewButton.IsVisible = !IsPlace && !_overflow.Contains(_viewButton);
        _thumbSlider.IsVisible = _thumbMode && Bounds.Width > 430;
        _fitHeader?.Invoke(); // suwak i „miniatury” pojawiają się i znikają - przyciski trzeba dopasować od nowa
    }

    /// <summary>Przełącza lista / miniatury dla bieżącego folderu i zapamiętuje wybór.</summary>
    public void ToggleThumbs()
    {
        if (IsPlace) return;
        bool on = !ViewPrefs.Thumbs(Cfg, State.CurrentPath);
        if (on && _shown.Count > MaxThumbItems)
        {
            App.Ops.Status(L.T($"Za dużo elementów na miniatury ({Fmt.Count(_shown.Count)}, najwyżej {MaxThumbItems}) - zostaje lista."));
            return;
        }
        ViewPrefs.SetThumbs(Cfg, State.CurrentPath, on);
        App.Ops.Save();
        ApplyViewMode();
        if (_thumbMode && IsRemote && !_remoteThumbs)
            App.Ops.Status(L.T("Miniatury na serwerze: ikony typów. Obrazy pobierzesz na miniatury z menu prawego przycisku („Pobieraj miniatury obrazów”)."));
        FocusList();
    }

    /// <summary>D6: pobieranie obrazów z serwera na miniatury - włączane ręcznie dla folderu.</summary>
    public void ToggleRemoteThumbs()
    {
        if (!IsRemote) return;
        ViewPrefs.SetRemoteThumbs(Cfg, State.CurrentPath, !_remoteThumbs);
        App.Ops.Save();
        _remoteThumbs = !_remoteThumbs;
        RebuildThumbs();
    }

    void SetThumbSize(int px, bool save)
    {
        px = ViewPrefs.ClampSize(px);
        if (Math.Abs(_thumbSlider.Value - px) > 0.5) _thumbSlider.Value = px;
        if (px == _thumbPx) return;
        _thumbPx = px;
        RebuildThumbs();
        if (save && App.Config != null && App.Config.ThumbSize != px)
        {
            App.Config.ThumbSize = px;
            App.Ops.Save();
            ThumbSizeChanged?.Invoke(this, px);
        }
    }

    void OnThumbSizeChanged(FilePane source, int px)
    {
        if (source != this) SetThumbSize(px, save: false);
    }

    /// <summary>Nowy rozmiar albo zgoda na pobieranie: kafelki od nowa.</summary>
    void RebuildThumbs()
    {
        if (!_thumbMode) return;
        SetThumbsSource(null);
        SetThumbsSource(_shown);
        SyncThumbsFromList();
    }

    // ---------------------------------------------------------- zaznaczenie: lista ↔ siatka

    /// <summary>Podmiana kafelków bez ruszania zaznaczenia: siatka zgłasza przy tym wszystko jako odznaczone.</summary>
    void SetThumbsSource(List<FileItem>? source)
    {
        _syncingSelection = true;
        try { _thumbs.ItemsSource = source; }
        finally { _syncingSelection = false; }
    }

    void SyncThumbsFromList()
    {
        if (!_thumbMode || _syncingSelection || _bulkSelection) return;
        _syncingSelection = true;
        try
        {
            // Numerami i naraz: dokładanie po jednym do SelectedItems przeszukuje całą listę przy każdym pliku.
            var wanted = _grid.SelectedItems.OfType<FileItem>().ToHashSet();
            _thumbs.Selection.BeginBatchUpdate();
            try
            {
                _thumbs.Selection.Clear();
                if (wanted.Count > 0 && _thumbs.ItemsSource is List<FileItem> tiles)
                    for (int i = 0; i < tiles.Count; i++)
                        if (wanted.Contains(tiles[i])) _thumbs.Selection.Select(i);
            }
            finally { _thumbs.Selection.EndBatchUpdate(); }
            if (_grid.SelectedItem != null) _thumbs.ScrollIntoView(_grid.SelectedItem);
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    void Thumbs_SelectionChanged(object? sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        _syncingSelection = true;
        try
        {
            foreach (var removed in e.RemovedItems) _grid.SelectedItems.Remove(removed);
            foreach (var added in e.AddedItems)
                if (!_grid.SelectedItems.Contains(added)) _grid.SelectedItems.Add(added);
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    // ---------------------------------------------------------- klawiatura i mysz

    void Thumbs_Wheel(object? sender, PointerWheelEventArgs e)
    {
        if (e.KeyModifiers != KeyModifiers.Control) return;
        SetThumbSize(_thumbPx + Math.Sign(e.Delta.Y) * 16, save: true);
        e.Handled = true;
    }

    static FileItem? ThumbItem(object? source) =>
        (source as Visual)?.FindAncestorOfType<ListBoxItem>(includeSelf: true)?.DataContext as FileItem;

    void Thumbs_PointerPressed(object? sender, PointerPressedEventArgs e)
    {
        var props = e.GetCurrentPoint(_thumbs).Properties;
        if ((e.Source as Visual)?.FindAncestorOfType<ScrollBar>(includeSelf: true) != null) return;
        var item = ThumbItem(e.Source);
        _thumbPendingSelectOnly = null;
        _thumbDragCandidate = false;
        if (props.IsRightButtonPressed)
        {
            if (item == null) _thumbs.SelectedItems?.Clear();
            else if (_thumbs.SelectedItems?.Contains(item) != true) _thumbs.SelectedItem = item;
            _thumbs.Focus();
            ShowContextMenu();
            e.Handled = true;
            return;
        }
        if (!props.IsLeftButtonPressed) return;
        if (item == null)
        {
            if (!e.KeyModifiers.HasFlag(KeyModifiers.Control)) _thumbs.SelectedItems?.Clear();
            _thumbs.Focus();
            e.Handled = true;
            return;
        }
        _thumbPress = e;
        _thumbPressPoint = e.GetPosition(_thumbs);
        _thumbDragCandidate = true;
        if (_thumbs.SelectedItems?.Contains(item) == true && e.KeyModifiers == KeyModifiers.None && _thumbs.SelectedItems.Count > 1)
        {
            // Klik w jeden z kilku zaznaczonych: zaznaczenie zmienia się po puszczeniu (inaczej nie da się przeciągnąć kilku).
            _thumbPendingSelectOnly = item;
            _thumbs.Focus();
            e.Handled = true;
        }
    }

    void Thumbs_PointerReleased(object? sender, PointerReleasedEventArgs e)
    {
        if (_thumbPendingSelectOnly != null) _thumbs.SelectedItem = _thumbPendingSelectOnly;
        _thumbPendingSelectOnly = null;
        _thumbDragCandidate = false;
    }

    async void Thumbs_PointerMoved(object? sender, PointerEventArgs e)
    {
        if (!_thumbDragCandidate) return;
        if (!e.GetCurrentPoint(_thumbs).Properties.IsLeftButtonPressed)
        {
            _thumbDragCandidate = false;
            return;
        }
        var p = e.GetPosition(_thumbs);
        if (Math.Abs(p.X - _thumbPressPoint.X) < 5 && Math.Abs(p.Y - _thumbPressPoint.Y) < 5) return;
        _thumbDragCandidate = false;
        _thumbPendingSelectOnly = null;
        if (_thumbPress is { } press)
        {
            _thumbPress = null;
            await StartDragAsync(press);
        }
    }

    /// <summary>Zmiana nazwy w widoku miniatur: okno zamiast pola nad nazwą.</summary>
    async void RenameWithDialog(string name, FileItem? target = null)
    {
        var item = ShownItem(name, target);
        if (item == null || TopLevel.GetTopLevel(this) is not Window owner) return;
        _grid.SelectedItem = item;
        var newName = await Dialogs.Input(owner, L.T("Zmień nazwę"), L.T("Nowa nazwa:"), item.Name, selectWithoutExtension: !item.IsDirectory);
        if (newName == null) return;
        _inlineItem = item;
        _renameBox.Text = newName;
        EndInlineRename(commit: true, refocus: true);
    }

    /// <summary>Kafelek: kwadrat z ikoną typu (wektor) i miniaturą nad nią, pod spodem nazwa w dwóch wierszach.</summary>
    sealed class ThumbTile : StackPanel
    {
        readonly FilePane _pane;
        readonly AvPath _icon;
        readonly Image _image;
        readonly TextBlock _name;
        readonly Grid _box;
        int _version;
        bool _requested;

        public ThumbTile(FilePane pane)
        {
            _pane = pane;
            int px = pane._thumbPx;
            Width = px + 16;
            Margin = new Thickness(4, 6, 4, 4);
            _icon = new AvPath { Width = Math.Min(64, px * 0.5), Height = Math.Min(64, px * 0.5), Stretch = Stretch.Uniform, HorizontalAlignment = HorizontalAlignment.Center, VerticalAlignment = VerticalAlignment.Center };
            _image = new Image { Stretch = Stretch.Uniform, Width = px, Height = px, IsVisible = false };
            RenderOptions.SetBitmapInterpolationMode(_image, Avalonia.Media.Imaging.BitmapInterpolationMode.HighQuality);
            _box = new Grid { Height = px, Children = { _icon, _image } };
            _name = new TextBlock { TextAlignment = TextAlignment.Center, TextWrapping = TextWrapping.Wrap, TextTrimming = TextTrimming.CharacterEllipsis, Height = 34, FontSize = 12, Margin = new Thickness(0, 4, 0, 0) };
            Children.Add(_box);
            Children.Add(_name);
            DataContextChanged += (_, _) => Reset();
            EffectiveViewportChanged += (_, e) =>
            {
                // Miniatura dopiero dla kafelka na ekranie (siatka nie wirtualizuje).
                if (!_requested && e.EffectiveViewport.Width > 0 && e.EffectiveViewport.Height > 0
                    && e.EffectiveViewport.Intersects(new Rect(Bounds.Size)))
                    Request();
            };
        }

        void Reset()
        {
            _version++;
            _requested = false;
            _image.IsVisible = false;
            _image.Source = null;
            _icon.IsVisible = true;
            var item = DataContext as FileItem;
            _icon.Data = Look.GeometryFor(item);
            _icon.Fill = Look.BrushFor(item);
            _name.Text = item?.DisplayName;
            ToolTip.SetTip(this, item?.Name);
        }

        async void Request()
        {
            if (DataContext is not FileItem item || item.IsDirectory || item.IsDrive) return;
            _requested = true;
            int version = _version;
            int px = _pane._thumbPx;
            bool remote = _pane._remoteThumbs;
            if (!Thumbnails.TryCached(item, px, remote, out var bmp))
                bmp = await Thumbnails.GetAsync(item, px, remote, () => Volatile.Read(ref _version) == version);
            if (version != _version || bmp == null) return;
            _image.Source = bmp;
            _image.IsVisible = true;
            _icon.IsVisible = false;
        }
    }
}
