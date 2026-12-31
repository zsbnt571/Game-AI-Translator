using W = System.Windows;
using WC = System.Windows.Controls;
using WI = System.Windows.Input;

namespace ScreenshotTranslationUiTester;

internal static class WpfSearchInteraction
{
    internal static void AddClearButton(WC.Grid frame, WC.TextBox input)
    {
        var padding = input.Padding;
        input.Padding = new(padding.Left, padding.Top, Math.Max(34, padding.Right), padding.Bottom);
        var clear = WpfThemeResources.Button("×", null, () => { input.Focus(); input.Clear(); });
        clear.HorizontalAlignment = W.HorizontalAlignment.Right;
        clear.VerticalAlignment = W.VerticalAlignment.Center;
        clear.Margin = new(0, 0, 4, 0);
        clear.Width = clear.Height = 26;
        clear.MinWidth = clear.MinHeight = 0;
        clear.Padding = new(0);
        clear.BorderThickness = new(0);
        clear.Background = System.Windows.Media.Brushes.Transparent;
        var hint = new WC.TextBlock();
        hint.SetBinding(WC.TextBlock.TextProperty, new System.Windows.Data.Binding
        { Source=clear, Path=new W.PropertyPath(W.Automation.AutomationProperties.NameProperty), StringFormat="{0} (Esc)" });
        clear.ToolTip = hint;
        W.Automation.AutomationProperties.SetAcceleratorKey(clear, "Esc");
        WpfUiLanguage.Property(clear, W.Automation.AutomationProperties.NameProperty, "清空搜索");
        W.Automation.AutomationProperties.SetAutomationId(clear, W.Automation.AutomationProperties.GetAutomationId(input) + "Clear");
        frame.Children.Add(clear);
        void Update() => clear.Visibility = input.Text.Length > 0 ? W.Visibility.Visible : W.Visibility.Collapsed;
        input.TextChanged += (_, _) => Update();
        input.PreviewKeyDown += (_, e) =>
        {
            if (e.Key != WI.Key.Escape || input.Text.Length == 0 || WI.Keyboard.Modifiers != WI.ModifierKeys.None) return;
            input.Clear();
            e.Handled = true;
        };
        Update();
    }

    internal static void EnableFind(W.FrameworkElement scope, WC.TextBox input)
    {
        W.Automation.AutomationProperties.SetAcceleratorKey(input, "Ctrl+F");
        var binding = new WI.CommandBinding(WI.ApplicationCommands.Find, (_, e) =>
        {
            if (!input.IsVisible || !input.IsEnabled) return;
            input.Focus(); input.SelectAll(); input.BringIntoView();
            e.Handled = true;
        }, (_, e) =>
        {
            if (!input.IsVisible || !input.IsEnabled) return;
            e.CanExecute = true; e.Handled = true;
        });
        scope.CommandBindings.Add(binding);
    }
}
