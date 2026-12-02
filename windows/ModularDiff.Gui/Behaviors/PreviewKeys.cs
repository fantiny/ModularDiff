using System.Windows;
using System.Windows.Input;

namespace ModularDiff.Gui.Behaviors;

/// <summary>
/// A command with a key gesture, matched while the key event tunnels down from the window — before
/// the focused control sees it — the way a window-level shortcut must (a pane treats Ctrl+Right as
/// word movement; Ctrl+Alt+Right is a block copy). Declared in XAML; the window has no key handler.
/// </summary>
public sealed class PreviewKeyBinding : Freezable
{
    public static readonly DependencyProperty KeyProperty = DependencyProperty.Register(nameof(Key), typeof(Key), typeof(PreviewKeyBinding),
        new PropertyMetadata(Key.None));
    public static readonly DependencyProperty ModifiersProperty = DependencyProperty.Register(nameof(Modifiers), typeof(ModifierKeys), typeof(PreviewKeyBinding),
        new PropertyMetadata(ModifierKeys.None));
    public static readonly DependencyProperty CommandProperty = DependencyProperty.Register(nameof(Command), typeof(ICommand), typeof(PreviewKeyBinding));
    public static readonly DependencyProperty CommandParameterProperty = DependencyProperty.Register(nameof(CommandParameter), typeof(object), typeof(PreviewKeyBinding));

    public Key Key { get => (Key)GetValue(KeyProperty); set => SetValue(KeyProperty, value); }
    public ModifierKeys Modifiers { get => (ModifierKeys)GetValue(ModifiersProperty); set => SetValue(ModifiersProperty, value); }
    public ICommand? Command { get => (ICommand?)GetValue(CommandProperty); set => SetValue(CommandProperty, value); }
    public object? CommandParameter { get => GetValue(CommandParameterProperty); set => SetValue(CommandParameterProperty, value); }

    protected override Freezable CreateInstanceCore() => new PreviewKeyBinding();

    internal bool Matches(KeyEventArgs e)
    {
        Key key = e.Key == Key.System ? e.SystemKey : e.Key;
        return key == Key && Keyboard.Modifiers == Modifiers;
    }
}

/// <summary>The shortcuts of an element, in order.</summary>
public sealed class PreviewKeyBindingCollection : List<PreviewKeyBinding>;

/// <summary>The shortcuts of an element; the first that matches a key press runs its command.</summary>
public static class PreviewKeys
{
    public static readonly DependencyProperty BindingsProperty = DependencyProperty.RegisterAttached(
        "Bindings", typeof(PreviewKeyBindingCollection), typeof(PreviewKeys), new PropertyMetadata(null, Changed));

    public static PreviewKeyBindingCollection? GetBindings(DependencyObject element) => (PreviewKeyBindingCollection?)element.GetValue(BindingsProperty);
    public static void SetBindings(DependencyObject element, PreviewKeyBindingCollection value) => element.SetValue(BindingsProperty, value);

    private static void Changed(DependencyObject element, DependencyPropertyChangedEventArgs args)
    {
        if (args.OldValue is not null && element is UIElement previous) previous.PreviewKeyDown -= OnPreviewKeyDown;
        if (args.NewValue is not null && element is UIElement current) current.PreviewKeyDown += OnPreviewKeyDown;
    }

    private static void OnPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Handled || sender is not DependencyObject element || GetBindings(element) is not { } bindings) return;
        foreach (PreviewKeyBinding binding in bindings)
        {
            if (!binding.Matches(e)) continue;
            e.Handled = true;
            if (binding.Command?.CanExecute(binding.CommandParameter) == true) binding.Command.Execute(binding.CommandParameter);
            return;
        }
    }
}

/// <summary>Carries a value into a place that has no DataContext of its own — a context menu, a
/// popup — from the element it is declared under.</summary>
public sealed class BindingProxy : Freezable
{
    public static readonly DependencyProperty DataProperty = DependencyProperty.Register(nameof(Data), typeof(object), typeof(BindingProxy));

    public object? Data { get => GetValue(DataProperty); set => SetValue(DataProperty, value); }

    protected override Freezable CreateInstanceCore() => new BindingProxy();
}
