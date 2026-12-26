using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Input;

namespace LiveSubs.App.Controls;

/// <summary>One choice. Words = more text the search should find ("Deutsch" for German).</summary>
public sealed record PickerItem(string Key, string Title, string? Note = null, string? Group = null, string Words = "")
{
    public bool Matches(string query) => query.Split(' ', StringSplitOptions.RemoveEmptyEntries).All(w =>
        $"{Title} {Note} {Words}".Contains(w, StringComparison.CurrentCultureIgnoreCase));

    /// <summary>What a screen reader says.</summary>
    public override string ToString() => Note is null ? Title : $"{Title}, {Note}";
}

/// <summary>A drop-down list with a search box. Type to filter, arrows and Enter to choose, Esc to leave.</summary>
public partial class SearchPicker : UserControl
{
    public static readonly DependencyProperty ItemsProperty = DependencyProperty.Register(nameof(Items), typeof(IReadOnlyList<PickerItem>), typeof(SearchPicker),
        new PropertyMetadata(Array.Empty<PickerItem>(), (d, _) => ((SearchPicker)d).ShowItems()));
    public static readonly DependencyProperty SelectedKeyProperty = DependencyProperty.Register(nameof(SelectedKey), typeof(string), typeof(SearchPicker),
        new FrameworkPropertyMetadata(null, FrameworkPropertyMetadataOptions.BindsTwoWayByDefault, (d, _) => ((SearchPicker)d).ShowChosen()));
    public static readonly DependencyProperty LabelProperty = DependencyProperty.Register(nameof(Label), typeof(string), typeof(SearchPicker),
        new PropertyMetadata("", (d, _) => ((SearchPicker)d).ShowChosen()));
    public static readonly DependencyProperty GlyphProperty = DependencyProperty.Register(nameof(Glyph), typeof(string), typeof(SearchPicker),
        new PropertyMetadata("", (d, _) => ((SearchPicker)d).ShowGlyph()));
    public static readonly DependencyProperty HasSearchProperty = DependencyProperty.Register(nameof(HasSearch), typeof(bool), typeof(SearchPicker), new PropertyMetadata(true));
    public static readonly DependencyProperty ButtonHeightProperty = DependencyProperty.Register(nameof(ButtonHeight), typeof(double), typeof(SearchPicker), new PropertyMetadata(36.0));

    public SearchPicker()
    {
        InitializeComponent();
        ShowGlyph();
    }

    public IReadOnlyList<PickerItem> Items { get => (IReadOnlyList<PickerItem>)GetValue(ItemsProperty); set => SetValue(ItemsProperty, value); }
    public string? SelectedKey { get => (string?)GetValue(SelectedKeyProperty); set => SetValue(SelectedKeyProperty, value); }
    /// <summary>What is chosen here, for screen readers.</summary>
    public string Label { get => (string)GetValue(LabelProperty); set => SetValue(LabelProperty, value); }
    public string Glyph { get => (string)GetValue(GlyphProperty); set => SetValue(GlyphProperty, value); }
    public bool HasSearch { get => (bool)GetValue(HasSearchProperty); set => SetValue(HasSearchProperty, value); }
    public double ButtonHeight { get => (double)GetValue(ButtonHeightProperty); set => SetValue(ButtonHeightProperty, value); }

    /// <summary>The user chose something else.</summary>
    public event EventHandler? Picked;
    /// <summary>The list is about to be seen; a good moment to refresh Items.</summary>
    public event EventHandler? Opening;

    private void ShowGlyph()
    {
        GlyphText.Text = Glyph;
        GlyphText.Visibility = Glyph.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
    }

    private void ShowChosen()
    {
        Chosen.Text = Items.FirstOrDefault(i => i.Key == SelectedKey)?.Title ?? "Choose";
        AutomationProperties.SetName(Opener, $"{Label}: {Chosen.Text}");
    }

    private void ShowItems()
    {
        var view = new ListCollectionView(Items.ToList());
        if (Items.Any(i => i.Group is not null)) view.GroupDescriptions.Add(new PropertyGroupDescription(nameof(PickerItem.Group)));
        view.Filter = o => Query.Text.Length == 0 || ((PickerItem)o).Matches(Query.Text);
        List.ItemsSource = view;
        MarkChosen();
        ShowChosen();
    }

    private void MarkChosen()
    {
        List.SelectedItem = Items.FirstOrDefault(i => i.Key == SelectedKey);
        if (List.SelectedItem is { } item && Flyout.IsOpen) List.ScrollIntoView(item);
    }

    private void Flyout_Opened(object? sender, EventArgs e)
    {
        // A click on the button closes the list; without this the same click would open it again.
        Opener.IsHitTestVisible = false;
        Query.Text = "";
        SearchRow.Visibility = HasSearch ? Visibility.Visible : Visibility.Collapsed;
        Surface.Width = Math.Max(Opener.ActualWidth, 260);
        Opening?.Invoke(this, EventArgs.Empty);
        // The popup has its own window, which can take the keyboard only once it is there.
        Dispatcher.BeginInvoke(() =>
        {
            MarkChosen();
            if (HasSearch) Query.Focus();
            else ((IInputElement?)List.ItemContainerGenerator.ContainerFromItem(List.SelectedItem) ?? List).Focus();
        }, System.Windows.Threading.DispatcherPriority.Input);
    }

    private void Flyout_Closed(object? sender, EventArgs e)
    {
        Opener.IsHitTestVisible = true;
        if (IsKeyboardFocusWithin || Keyboard.FocusedElement is null) Opener.Focus();
    }

    private void Take(object? item)
    {
        if (item is not PickerItem p) return;
        var changed = p.Key != SelectedKey;
        SetCurrentValue(SelectedKeyProperty, p.Key);
        Flyout.IsOpen = false;
        Opener.Focus();
        if (changed) Picked?.Invoke(this, EventArgs.Empty);
    }

    private void Query_TextChanged(object sender, TextChangedEventArgs e)
    {
        Hint.Visibility = Query.Text.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        ((ICollectionView)List.ItemsSource)?.Refresh();
        Nothing.Visibility = List.Items.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        if (Query.Text.Length > 0) List.SelectedIndex = List.Items.Count > 0 ? 0 : -1;
        else MarkChosen();
    }

    /// <summary>The keyboard stays in the search box while the arrows move through the list.</summary>
    private void Query_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        switch (e.Key)
        {
            case Key.Down or Key.Up when List.Items.Count > 0:
                List.SelectedIndex = Math.Clamp(List.SelectedIndex + (e.Key == Key.Down ? 1 : -1), 0, List.Items.Count - 1);
                List.ScrollIntoView(List.SelectedItem);
                break;
            case Key.Enter: Take(List.SelectedItem); break;
            case Key.Escape: Flyout.IsOpen = false; break;
            default: return;
        }
        e.Handled = true;
    }

    private void List_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is Key.Enter or Key.Space) Take(List.SelectedItem);
        else if (e.Key == Key.Escape) Flyout.IsOpen = false;
        else return;
        e.Handled = true;
    }

    private void List_PreviewMouseLeftButtonUp(object sender, MouseButtonEventArgs e)
    {
        if (ItemsControl.ContainerFromElement(List, (DependencyObject)e.OriginalSource) is ListBoxItem item) Take(item.DataContext);
    }

    private void Opener_Click(object sender, RoutedEventArgs e) => Flyout.IsOpen = !Flyout.IsOpen;

    private void Opener_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key is not (Key.Down or Key.F4 or Key.Enter)) return;
        Flyout.IsOpen = true;
        e.Handled = true;
    }
}
