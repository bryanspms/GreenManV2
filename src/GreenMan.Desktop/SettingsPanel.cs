using Avalonia;
using Avalonia.Media;
using Avalonia.Controls;
using System.Windows;

namespace GreenMan.Desktop
{
    public class SettingsPanel : UserControl
    {
        public SettingsPanel()
        {
            // Initialize the settings panel
            this.Width = 200;
            this.Height = 150;
            this.Background = Brushes.White;
            this.BorderBrush = Brushes.Gray;
            this.BorderThickness = new Thickness(1);
            this.Content = "Settings";
        }

        // Properties for settings panel
        public string CloudApiBase { get; set; } = "https://api.greenman.ai";
        public string ApiKey { get; set; } = "";
        public string SearchApiKey { get; set; } = "";
        public string PermissionProfile { get; set; } = "Strict";

        // Method to update the settings panel
        public void UpdateSettings()
        {
            // Update settings panel UI
            // This would be implemented with actual UI updates
        }
    }
}