using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using ModularDiff.Gui.Controls;
using ModularDiff.Presentation.Abstractions;
using ModularDiff.Presentation.Tabs;

namespace ModularDiff.Gui.Behaviors;

/// <summary>Pure view reactions that XAML has no property for: a wheel that scrolls sideways, two
/// lists that scroll together, files dropped on the window, a tab caption fitted to its tab. None of
/// them decides anything — they forward to a command or move the view.</summary>
public static class ControlBehaviors
{
    // ── the mouse wheel scrolls a horizontal strip sideways (a ScrollViewer maps the wheel to its vertical axis only) ──

    public static readonly DependencyProperty HorizontalWheelProperty = DependencyProperty.RegisterAttached(
        "HorizontalWheel", typeof(bool), typeof(ControlBehaviors), new PropertyMetadata(false, HorizontalWheelChanged));

    public static bool GetHorizontalWheel(DependencyObject element) => (bool)element.GetValue(HorizontalWheelProperty);
    public static void SetHorizontalWheel(DependencyObject element, bool value) => element.SetValue(HorizontalWheelProperty, value);

    private static void HorizontalWheelChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not UIElement target) return;
        if (args.OldValue is true) target.PreviewMouseWheel -= OnHorizontalWheel;
        if (args.NewValue is true) target.PreviewMouseWheel += OnHorizontalWheel;
    }

    private static void OnHorizontalWheel(object sender, MouseWheelEventArgs e)
    {
        // Without an overflow the wheel is left alone.
        if (sender is not ScrollViewer strip || strip.ScrollableWidth <= 0) return;
        strip.ScrollToHorizontalOffset(strip.HorizontalOffset - e.Delta * (80.0 / Mouse.MouseWheelDeltaForOneLine));
        e.Handled = true;
    }

    // ── two lists scroll together ──

    public static readonly DependencyProperty ScrollPeerProperty = DependencyProperty.RegisterAttached(
        "ScrollPeer", typeof(UIElement), typeof(ControlBehaviors), new PropertyMetadata(null, ScrollPeerChanged));

    public static UIElement? GetScrollPeer(DependencyObject element) => (UIElement?)element.GetValue(ScrollPeerProperty);
    public static void SetScrollPeer(DependencyObject element, UIElement? value) => element.SetValue(ScrollPeerProperty, value);

    private static readonly HashSet<object> Syncing = [];

    private static void ScrollPeerChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not UIElement target) return;
        if (args.OldValue is not null) target.RemoveHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnPeerScrolled));
        if (args.NewValue is not null) target.AddHandler(ScrollViewer.ScrollChangedEvent, new ScrollChangedEventHandler(OnPeerScrolled));
    }

    private static void OnPeerScrolled(object sender, ScrollChangedEventArgs e)
    {
        // Only a scroll of the list's own viewer counts — not a size change, and not one the sync itself caused.
        if (e.VerticalChange == 0 || e.OriginalSource is not ScrollViewer source || Syncing.Contains(sender)) return;
        if (sender is not DependencyObject self || GetScrollPeer(self) is not DependencyObject peer || FindChild<ScrollViewer>(peer) is not { } target) return;
        Syncing.Add(peer);
        try { target.ScrollToVerticalOffset(source.VerticalOffset); }
        finally { Syncing.Remove(peer); }
    }

    // ── files dropped on the window ──

    public static readonly DependencyProperty DropCommandProperty = DependencyProperty.RegisterAttached(
        "DropCommand", typeof(ICommand), typeof(ControlBehaviors), new PropertyMetadata(null, DropCommandChanged));

    public static ICommand? GetDropCommand(DependencyObject element) => (ICommand?)element.GetValue(DropCommandProperty);
    public static void SetDropCommand(DependencyObject element, ICommand? value) => element.SetValue(DropCommandProperty, value);

    private static void DropCommandChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not UIElement target) return;
        target.AllowDrop = args.NewValue is not null;
        if (args.OldValue is not null) target.Drop -= OnDrop;
        if (args.NewValue is not null) target.Drop += OnDrop;
    }

    private static void OnDrop(object sender, DragEventArgs e)
    {
        if (e.Data.GetData(DataFormats.FileDrop) is not string[] paths || paths.Length == 0) return;
        if (sender is not FrameworkElement target || GetDropCommand(target) is not { } command) return;
        // Two files fill both boxes; one fills the half of the window it was dropped on.
        bool onLeftHalf = e.GetPosition(target).X < target.ActualWidth / 2;
        var drop = new FileDrop(paths, onLeftHalf);
        if (command.CanExecute(drop)) command.Execute(drop);
        e.Handled = true;
    }

    internal static T? FindChild<T>(DependencyObject? parent) where T : DependencyObject
    {
        if (parent is null) return null;
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(parent); i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is T typed) return typed;
            if (FindChild<T>(child) is { } found) return found;
        }
        return null;
    }
}

/// <summary>A caption fitted to the width its tab allows: a long file name is trimmed in the middle so
/// its extension stays visible. The view model's title is the source; the text shown is the fitted
/// title, recomputed when either the title or the width changes.</summary>
public static class FittedText
{
    public static readonly DependencyProperty SourceProperty = DependencyProperty.RegisterAttached(
        "Source", typeof(string), typeof(FittedText), new PropertyMetadata(null, Changed));
    public static readonly DependencyProperty BudgetProperty = DependencyProperty.RegisterAttached(
        "Budget", typeof(double), typeof(FittedText), new PropertyMetadata(double.PositiveInfinity, Changed));

    public static string? GetSource(DependencyObject element) => (string?)element.GetValue(SourceProperty);
    public static void SetSource(DependencyObject element, string? value) => element.SetValue(SourceProperty, value);
    public static double GetBudget(DependencyObject element) => (double)element.GetValue(BudgetProperty);
    public static void SetBudget(DependencyObject element, double value) => element.SetValue(BudgetProperty, value);

    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not TextBlock text || GetSource(text) is not { } source) return;
        double budget = GetBudget(text);
        text.Text = double.IsInfinity(budget) || budget <= 0 ? source : TabCaption.Fit(text, source, budget);
    }
}

/// <summary>The strip of file tabs. A file tab is never wider than the Folder tab (the user's yardstick
/// for "one tab's worth of width"), so its caption is fitted; the tab that became selected is brought
/// into view once the strip has laid it out.</summary>
public static class TabStrip
{
    public static readonly DependencyProperty WidthReferenceProperty = DependencyProperty.RegisterAttached(
        "WidthReference", typeof(FrameworkElement), typeof(TabStrip), new PropertyMetadata(null, WidthReferenceChanged));

    public static FrameworkElement? GetWidthReference(DependencyObject element) => (FrameworkElement?)element.GetValue(WidthReferenceProperty);
    public static void SetWidthReference(DependencyObject element, FrameworkElement? value) => element.SetValue(WidthReferenceProperty, value);

    private const double MinTabWidth = 110, CaptionChrome = 8 + 6 + 5 + 22;   // padding, the gap, the ×

    private static void WidthReferenceChanged(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (element is not ListBox list) return;
        if (args.OldValue is FrameworkElement previous) previous.SizeChanged -= ReferenceResized(list);
        if (args.NewValue is not FrameworkElement reference) return;
        reference.SizeChanged += ReferenceResized(list);
        list.ItemContainerGenerator.StatusChanged += (_, _) => Apply(list);
        list.SizeChanged += (_, _) => Apply(list);
        list.SelectionChanged += (_, _) => BringSelectedIntoView(list);
    }

    private static SizeChangedEventHandler ReferenceResized(ListBox list) => (_, e) => { if (e.WidthChanged) Apply(list); };

    /// <summary>Limits every tab to the reference's width and fits its caption into what is left of it.</summary>
    public static void Apply(ListBox list)
    {
        if (GetWidthReference(list) is not { } reference) return;
        foreach (object item in list.Items)
        {
            if (list.ItemContainerGenerator.ContainerFromItem(item) is not ListBoxItem container) continue;
            bool blank = item is TextSessionViewModel { IsBlank: true };
            container.MaxWidth = blank ? double.PositiveInfinity : Math.Max(reference.ActualWidth, MinTabWidth);
            if (FindCaption(container) is { } caption) FittedText.SetBudget(caption, container.MaxWidth - CaptionChrome);
        }
    }

    private static TextBlock? FindCaption(DependencyObject container)
    {
        for (int i = 0; i < VisualTreeHelper.GetChildrenCount(container); i++)
        {
            var child = VisualTreeHelper.GetChild(container, i);
            if (child is TextBlock { } text && FittedText.GetSource(text) is not null) return text;
            if (FindCaption(child) is { } found) return found;
        }
        return null;
    }

    private static void BringSelectedIntoView(ListBox list)
    {
        if (list.SelectedItem is not { } selected) return;
        list.Dispatcher.BeginInvoke(DispatcherPriority.Loaded, new Action(() =>
        {
            if (list.ItemContainerGenerator.ContainerFromItem(selected) is ListBoxItem container) container.BringIntoView();
        }));
    }
}
