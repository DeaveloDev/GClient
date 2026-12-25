using System.Windows;

namespace GClient.Behaviors;

/// <summary>
/// Marks a button as a two-state action toggle so its template can switch
/// between the idle (start) and active (stop) glass layers.
/// </summary>
public static class ActionToggle
{
    public static readonly DependencyProperty IsActiveProperty =
        DependencyProperty.RegisterAttached(
            "IsActive", typeof(bool), typeof(ActionToggle),
            new FrameworkPropertyMetadata(false));

    public static readonly DependencyProperty ActiveContentProperty =
        DependencyProperty.RegisterAttached(
            "ActiveContent", typeof(object), typeof(ActionToggle),
            new FrameworkPropertyMetadata(null));

    public static bool GetIsActive(DependencyObject element) =>
        (bool)element.GetValue(IsActiveProperty);

    public static void SetIsActive(DependencyObject element, bool value) =>
        element.SetValue(IsActiveProperty, value);

    public static object? GetActiveContent(DependencyObject element) =>
        element.GetValue(ActiveContentProperty);

    public static void SetActiveContent(DependencyObject element, object? value) =>
        element.SetValue(ActiveContentProperty, value);
}
