using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Explorer3000.Dialogs;
using Explorer3000.Models;
using Explorer3000.Services;

namespace Explorer3000.Controls;

/// <summary>
/// Widok miniatur (faza 1.5, D5 i D6): siatka obok listy szczegółów, przełączana przyciskiem w nagłówku panelu
/// i zapamiętana dla folderu. Zaznaczenie żyje w liście szczegółów (<see cref="Files"/>) - wszystkie akcje panelu działają
/// bez zmian; siatka tylko je pokazuje i przekazuje kliknięcia. W siatce nie ma zaznaczania prostokątem ani zmiany nazwy
/// w miejscu (zmiana nazwy - okno).
/// </summary>
public partial class FilePane
{
    public static readonly DependencyProperty ThumbPixelsProperty = DependencyProperty.Register(
        nameof(ThumbPixels), typeof(int), typeof(FilePane), new PropertyMetadata(ViewPrefs.DefaultSize));

    public static readonly DependencyProperty ThumbCellProperty = DependencyProperty.Register(
        nameof(ThumbCell), typeof(double), typeof(FilePane), new PropertyMetadata((double)ViewPrefs.DefaultSize + 16));

    public static readonly DependencyProperty RemoteThumbsOnProperty = DependencyProperty.Register(
        nameof(RemoteThumbsOn), typeof(bool), typeof(FilePane), new PropertyMetadata(false));

    /// <summary>Rozmiar miniatury w pikselach (wspólny dla programu, suwak i Ctrl+kółko).</summary>
    public int ThumbPixels
    {
        get => (int)GetValue(ThumbPixelsProperty);
        set => SetValue(ThumbPixelsProperty, value);
    }

    /// <summary>Szerokość kafelka (miniatura + margines na nazwę).</summary>
    public double ThumbCell
    {
        get => (double)GetValue(ThumbCellProperty);
        set => SetValue(ThumbCellProperty, value);
    }

    /// <summary>Folder na serwerze z włączonym pobieraniem obrazów na miniatury (D6).</summary>
    public bool RemoteThumbsOn
    {
        get => (bool)GetValue(RemoteThumbsOnProperty);
        set => SetValue(RemoteThumbsOnProperty, value);
    }

    bool _thumbMode;
    bool _syncingSelection;
    Point _thumbDragStart;
    bool _thumbDragCandidate;
    object? _thumbPendingSelectOnly;

    /// <summary>Panel pokazuje miniatury zamiast listy.</summary>
    public bool ThumbMode => _thumbMode;

    void InitThumbs()
    {
        ApplyThumbSize(App.Config?.ThumbSize ?? ViewPrefs.DefaultSize, save: false);
        ThumbSlider.Minimum = ViewPrefs.MinSize;
        ThumbSlider.Maximum = ViewPrefs.MaxSize;
        ThumbSlider.Value = ThumbPixels;
        ThumbSlider.ValueChanged += (_, e) => ApplyThumbSize((int)Math.Round(e.NewValue), save: true);

        Files.SelectionChanged += (_, _) => SyncThumbsFromList();
        Thumbs.SelectionChanged += Thumbs_SelectionChanged;
        Thumbs.PreviewKeyDown += Thumbs_PreviewKeyDown;
        Thumbs.PreviewTextInput += Files_PreviewTextInput;
        Thumbs.PreviewMouseLeftButtonDown += Thumbs_PreviewMouseLeftButtonDown;
        Thumbs.PreviewMouseLeftButtonUp += Thumbs_PreviewMouseLeftButtonUp;
        Thumbs.PreviewMouseMove += Thumbs_PreviewMouseMove;
        Thumbs.PreviewMouseRightButtonDown += Thumbs_PreviewMouseRightButtonDown;
        Thumbs.PreviewMouseRightButtonUp += Thumbs_PreviewMouseRightButtonUp;
        Thumbs.PreviewMouseWheel += Thumbs_PreviewMouseWheel;
        Thumbs.Loaded += (_, _) => UpdatePanelItemSize();
    }

    /// <summary>Widok dla bieżącego folderu (po każdej nawigacji): lista albo miniatury, pobieranie z serwera.</summary>
    void ApplyViewMode()
    {
        var path = State.CurrentPath;
        bool thumbs = !IsThisPc && App.Config != null && ViewPrefs.Thumbs(App.Config, path);
        RemoteThumbsOn = IsRemote && App.Config != null && ViewPrefs.RemoteThumbs(App.Config, path);
        if (thumbs == _thumbMode)
        {
            UpdateViewButton();
            return;
        }
        // Wejście do folderu z innym widokiem chowa kontrolkę z fokusem: bez przeniesienia go klawisze (np. Backspace) milkną.
        bool refocus = (_thumbMode ? (UIElement)Thumbs : Files).IsKeyboardFocusWithin;
        _thumbMode = thumbs;
        if (_inlineItem != null) EndInlineRename(commit: true, refocus: false);
        SetThumbsSource(thumbs ? _shown : null);
        UpdateViewHosts();
        UpdateViewButton();
        if (thumbs) SyncThumbsFromList();
        if (refocus) FocusList();
    }

    /// <summary>Która z dwóch kontrolek jest widoczna (lista ukryta przy komunikacie błędu - wtedy obie).</summary>
    void UpdateViewHosts()
    {
        bool listOk = Files.Visibility == Visibility.Visible;
        FilesHost.Visibility = _thumbMode ? Visibility.Collapsed : Visibility.Visible;
        Thumbs.Visibility = _thumbMode && listOk ? Visibility.Visible : Visibility.Collapsed;
    }

    void UpdateViewButton()
    {
        ViewIcon.Symbol = _thumbMode ? Wpf.Ui.Controls.SymbolRegular.TextBulletListLtr24 : Wpf.Ui.Controls.SymbolRegular.Grid24;
        ViewButton.ToolTip = _thumbMode ? L.T("Lista szczegółów (zapamiętane dla tego folderu)") : L.T("Miniatury (zapamiętane dla tego folderu)");
        ViewButton.Visibility = IsThisPc || _overflow.Contains(ViewButton) ? Visibility.Collapsed : Visibility.Visible;
        ThumbSlider.Visibility = _thumbMode && ActualWidth > 430 ? Visibility.Visible : Visibility.Collapsed;
        Dispatcher.InvokeAsync(FitHeader, System.Windows.Threading.DispatcherPriority.Loaded); // suwak i „miniatury” się pojawiają i znikają
    }

    void View_Click(object sender, RoutedEventArgs e) => ToggleThumbs();

    /// <summary>Przełącza lista / miniatury dla bieżącego folderu i zapamiętuje wybór.</summary>
    public void ToggleThumbs()
    {
        if (IsThisPc || App.Config == null) return;
        ViewPrefs.SetThumbs(App.Config, State.CurrentPath, !_thumbMode);
        App.Ops.SaveConfig();
        ApplyViewMode();
        if (_thumbMode && IsRemote && !RemoteThumbsOn)
            App.Ops.Status(L.T("Miniatury na serwerze: ikony typów. Obrazy pobierzesz na miniatury z menu prawego przycisku („Pobieraj miniatury obrazów”)."));
        FocusList();
    }

    /// <summary>D6: pobieranie obrazów z serwera na miniatury - włączane ręcznie dla folderu.</summary>
    public void ToggleRemoteThumbs()
    {
        if (!IsRemote || App.Config == null) return;
        ViewPrefs.SetRemoteThumbs(App.Config, State.CurrentPath, !RemoteThumbsOn);
        App.Ops.SaveConfig();
        ApplyViewMode();
    }

    void ApplyThumbSize(int px, bool save)
    {
        px = ViewPrefs.ClampSize(px);
        if (px == ThumbPixels && !double.IsNaN(ThumbCell) && ThumbCell == px + 16 && save) return;
        ThumbPixels = px;
        ThumbCell = px + 16;
        UpdatePanelItemSize();
        if (Math.Abs(ThumbSlider.Value - px) > 0.5) ThumbSlider.Value = px;
        if (save && App.Config != null && App.Config.ThumbSize != px)
        {
            App.Config.ThumbSize = px;
            App.Ops.SaveConfig();
            SizeChangedElsewhere?.Invoke(this, px);
        }
    }

    /// <summary>Rozmiar miniatur zmieniony w jednym panelu - pozostałe panele okna dostosowują się (rozmiar jest wspólny).</summary>
    public static event Action<FilePane, int>? SizeChangedElsewhere;

    void OnThumbSizeChangedElsewhere(FilePane source, int px)
    {
        if (source != this) ApplyThumbSize(px, save: false);
    }

    /// <summary>Kafelek: obramowanie 3 + 1,5 z każdej strony, margines 4; nazwa w dwóch wierszach.</summary>
    void UpdatePanelItemSize()
    {
        if (Visuals.FindChild<Wpf.Ui.Controls.VirtualizingWrapPanel>(Thumbs) is { } panel)
            panel.ItemSize = new Size(ThumbCell + 8 + 9, ThumbPixels + 50 + 9);
    }

    // ---------------------------------------------------------- zaznaczenie: lista szczegółów ↔ siatka

    /// <summary>Podmiana kafelków bez ruszania zaznaczenia: siatka zgłasza przy tym wszystko jako odznaczone.</summary>
    void SetThumbsSource(List<FileItem>? source)
    {
        _syncingSelection = true;
        try { Thumbs.ItemsSource = source; }
        finally { _syncingSelection = false; }
    }

    void SyncThumbsFromList()
    {
        if (!_thumbMode || _syncingSelection) return;
        _syncingSelection = true;
        try
        {
            Thumbs.SelectedItems.Clear();
            foreach (var item in Files.SelectedItems) Thumbs.SelectedItems.Add(item);
            if (Files.SelectedItem != null) Thumbs.ScrollIntoView(Files.SelectedItem);
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    void Thumbs_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_syncingSelection) return;
        _syncingSelection = true;
        try
        {
            foreach (var removed in e.RemovedItems) Files.SelectedItems.Remove(removed);
            foreach (var added in e.AddedItems)
                if (!Files.SelectedItems.Contains(added)) Files.SelectedItems.Add(added);
        }
        finally
        {
            _syncingSelection = false;
        }
    }

    // ---------------------------------------------------------- klawiatura i mysz w siatce

    void Thumbs_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        // Strzałki, Home / End, strony - ruch po siatce robi sama lista; reszta skrótów jak w liście szczegółów.
        if (e.Key is Key.Left or Key.Right or Key.Up or Key.Down or Key.Home or Key.End or Key.PageUp or Key.PageDown
            && (Keyboard.Modifiers & ModifierKeys.Alt) == 0)
            return;
        if (e.Key == Key.Add && Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.OemPlus && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ApplyThumbSize(ThumbPixels + 16, save: true);
            e.Handled = true;
            return;
        }
        if (e.Key == Key.Subtract && Keyboard.Modifiers == ModifierKeys.Control || e.Key == Key.OemMinus && Keyboard.Modifiers == ModifierKeys.Control)
        {
            ApplyThumbSize(ThumbPixels - 16, save: true);
            e.Handled = true;
            return;
        }
        Files_PreviewKeyDown(sender, e);
    }

    void Thumbs_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        if (Keyboard.Modifiers != ModifierKeys.Control) return;
        ApplyThumbSize(ThumbPixels + Math.Sign(e.Delta) * 16, save: true);
        e.Handled = true;
    }

    static ListBoxItem? ThumbAt(object source) => Visuals.FindAncestor<ListBoxItem>(source as DependencyObject);

    void Thumbs_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        _thumbPendingSelectOnly = null;
        _thumbDragCandidate = false;
        if (Visuals.FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource as DependencyObject) != null) return;
        var container = ThumbAt(e.OriginalSource);
        if (container == null)
        {
            if (!Keyboard.Modifiers.HasFlag(ModifierKeys.Control)) Thumbs.UnselectAll();
            Thumbs.Focus();
            e.Handled = true;
            return;
        }
        if (e.ClickCount == 2)
        {
            if (container.DataContext is FileItem item) OpenItem(item);
            e.Handled = true;
            return;
        }
        _thumbDragStart = e.GetPosition(Thumbs);
        _thumbDragCandidate = true;
        // Klik w jeden z kilku zaznaczonych: zaznaczenie zmienia się dopiero po puszczeniu (inaczej nie da się przeciągnąć kilku).
        if (container.IsSelected && Keyboard.Modifiers == ModifierKeys.None && Thumbs.SelectedItems.Count > 1)
        {
            _thumbPendingSelectOnly = container.DataContext;
            container.Focus();
            e.Handled = true;
        }
    }

    void Thumbs_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (_thumbPendingSelectOnly != null) Thumbs.SelectedItem = _thumbPendingSelectOnly;
        _thumbPendingSelectOnly = null;
        _thumbDragCandidate = false;
    }

    void Thumbs_PreviewMouseMove(object sender, MouseEventArgs e)
    {
        if (!_thumbDragCandidate) return;
        if (e.LeftButton != MouseButtonState.Pressed)
        {
            _thumbDragCandidate = false;
            return;
        }
        var pos = e.GetPosition(Thumbs);
        if (Math.Abs(pos.X - _thumbDragStart.X) < SystemParameters.MinimumHorizontalDragDistance &&
            Math.Abs(pos.Y - _thumbDragStart.Y) < SystemParameters.MinimumVerticalDragDistance)
            return;
        _thumbDragCandidate = false;
        _thumbPendingSelectOnly = null;
        StartDrag(Thumbs);
    }

    void Thumbs_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        Activate();
        if (Visuals.FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource as DependencyObject) != null) return;
        var container = ThumbAt(e.OriginalSource);
        if (container == null) Thumbs.UnselectAll();
        else if (!container.IsSelected) Thumbs.SelectedItem = container.DataContext;
        Thumbs.Focus();
        e.Handled = true;
    }

    void Thumbs_PreviewMouseRightButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (Visuals.FindAncestor<System.Windows.Controls.Primitives.ScrollBar>(e.OriginalSource as DependencyObject) != null) return;
        e.Handled = true;
        ShowContextMenu();
    }

    /// <summary>Zmiana nazwy w widoku miniatur: okno zamiast pola nad nazwą.</summary>
    void RenameWithDialog(string name, FileItem? target = null)
    {
        var item = FindShown(name, target);
        if (item == null) return;
        Files.SelectedItem = item;
        var dlg = new InputDialog(L.T("Zmień nazwę"), L.T("Nowa nazwa:"), item.Name, selectWithoutExtension: !item.IsDirectory) { Owner = Window.GetWindow(this) };
        if (dlg.ShowDialog() != true) return;
        _inlineItem = item;
        RenameBox.Text = dlg.Value;
        EndInlineRename(commit: true, refocus: true);
    }
}
