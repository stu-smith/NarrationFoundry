using System.Windows;
using System.Windows.Controls;
using NarrationFoundry.Core.Engine;
using WhiteLightRising.Foundry;

namespace NarrationFoundry.App.Views;

/// <summary>The settings window's section for Qwen voices: whether the large model may be used.</summary>
public static class QwenSettings
{
    public static UIElement Create(Window owner, RuntimeManager runtime)
    {
        var large = new CheckBox { Content = "Enable the 1.7B model", IsChecked = runtime.IsLargeQwenEnabled };
        large.Click += (_, _) =>
        {
            bool on = large.IsChecked == true;
            if (on && RuntimeManager.QwenVariant != "cuda" &&
                !MessageDialog.Confirm(owner, "Enable the 1.7B model?",
                    "This machine has no NVIDIA GPU, so the 1.7B model would run on the CPU: about a minute per 10 seconds of speech. " +
                    "0.6B is recommended on this machine.", "Enable anyway"))
            {
                large.IsChecked = false;
                return;
            }
            runtime.IsLargeQwenEnabled = on;
        };

        var panel = new StackPanel();
        panel.Children.Add(large);
        panel.Children.Add(new TextBlock
        {
            Text = "Qwen voices use the 0.6B model unless a project chooses 1.7B, which needs this. 1.7B needs an NVIDIA GPU " +
                   "(on the CPU it is several times slower than real time) and another 4.5 GB download. It is needed for " +
                   "style instructions and voice design.",
            Style = (Style)owner.FindResource("DimText"),
            Margin = new Thickness(0, 6, 0, 0),
        });
        return panel;
    }
}
