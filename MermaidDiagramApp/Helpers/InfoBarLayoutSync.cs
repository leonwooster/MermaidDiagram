using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;

namespace MermaidDiagramApp.Helpers
{
    /// <summary>
    /// Keeps an InfoBar's <see cref="UIElement.Visibility"/> in step with <see cref="InfoBar.IsOpen"/> (v2.0.2).
    /// A closed InfoBar collapses its content but still takes part in layout, so its Margin (and the Spacing of a
    /// parent StackPanel) reserved dead space: five closed row-0 bars left a 60px blank band above the menu bar.
    /// Collapsing a closed bar removes it from layout entirely; an open bar is Visible with its XAML margins intact.
    /// The callback fires for every IsOpen change: code-behind assignments, bindings and the user's close button.
    /// </summary>
    public static class InfoBarLayoutSync
    {
        /// <summary>Visible while open, Collapsed (no layout space, margins included) while closed.</summary>
        public static Visibility VisibilityFor(bool isOpen) => isOpen ? Visibility.Visible : Visibility.Collapsed;

        /// <summary>
        /// Applies the current state and tracks IsOpen from now on. Call after InitializeComponent() (from code,
        /// not XAML) for every InfoBar; null entries (not yet realized) are skipped.
        /// </summary>
        public static void Attach(params InfoBar?[] infoBars)
        {
            foreach (var infoBar in infoBars)
            {
                if (infoBar == null) continue;
                Apply(infoBar);
                infoBar.RegisterPropertyChangedCallback(InfoBar.IsOpenProperty, OnIsOpenChanged);
            }
        }

        private static void OnIsOpenChanged(DependencyObject sender, DependencyProperty property)
        {
            if (sender is InfoBar infoBar) Apply(infoBar);
        }

        private static void Apply(InfoBar infoBar)
        {
            var visibility = VisibilityFor(infoBar.IsOpen);
            if (infoBar.Visibility != visibility) infoBar.Visibility = visibility;
        }
    }
}
