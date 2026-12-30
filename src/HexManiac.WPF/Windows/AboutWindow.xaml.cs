using HavenSoft.HexManiac.Core;
using HavenSoft.HexManiac.Core.Models;
using System.Windows.Navigation;

namespace HavenSoft.HexManiac.WPF.Windows {
   partial class AboutWindow {
      public AboutWindow(IMetadataInfo metadata) {
         InitializeComponent();
         Version.Text = $"Version {CrispyEdition.FullVersion(metadata)}";
         Usage.Text = GetUsageText(metadata);
      }

      public static string GetUsageText(IMetadataInfo metadata) {
         return "Unofficial edition with map and tileset tools. Please report bugs on its own GitHub page.";
      }

      private void Navigate(object sender, RequestNavigateEventArgs e) {
         NativeProcess.Start(e.Uri.AbsoluteUri);
         e.Handled = true;
      }
   }
}
