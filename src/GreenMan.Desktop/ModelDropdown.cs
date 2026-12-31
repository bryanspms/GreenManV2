using Avalonia;
using Avalonia.Controls;
using Avalonia.Media;

namespace GreenMan.Desktop;

public partial class ModelDropdown : UserControl
{
    public string SelectedModel { get; set; } = "default";
    public string SelectedType { get; set; } = "Local";

    public ModelDropdown()
    {
        Width = 200;
        Height = 30;
        Background = Brushes.White;
        BorderBrush = Brushes.Gray;
        BorderThickness = new Thickness(1);
    }

    public void ToggleModelType()
    {
        SelectedType = SelectedType == "Local" ? "Cloud" : "Local";
    }

    public void UpdateUI()
    {
        // Update UI based on selected model and type
    }
}