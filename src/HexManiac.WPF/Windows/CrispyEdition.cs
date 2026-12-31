using HavenSoft.HexManiac.Core.Models;
using System;
using System.Linq;
using System.Net.Http;

namespace HavenSoft.HexManiac.WPF.Windows {
   /// <summary>
   /// What makes this build different from the official HexManiacAdvance: its name, its own version, and where updates and issues go.
   /// The HMA version (SharedAssemblyInfo) stays the official one, because it's saved in every .toml.
   /// </summary>
   public static class CrispyEdition {
      public const string Name = "HexManiacAdvance Crispy";
      public const string Version = "1.0.0";
      public const string RepoUrl = "https://github.com/CrispyMcAngels/HexManiacAdvance-Crispy";
      public const string ReleaseUrl = RepoUrl + "/releases";
      public const string IssuesUrl = RepoUrl + "/issues";
      public const string OriginalUrl = "https://github.com/haven1433/HexManiacAdvance";

      // for the links in the XAML: x:Static gives the value as it is, and NavigateUri only takes a Uri
      public static Uri RepoLink { get; } = new(RepoUrl);
      public static Uri ReleaseLink { get; } = new(ReleaseUrl);
      public static Uri OriginalLink { get; } = new(OriginalUrl);
      public static Uri LicenseLink { get; } = new(RepoUrl + "/blob/master/LICENSE");

      /// <summary> Releases are tagged like crispy-v1.0.0 </summary>
      public const string TagPrefix = "crispy-v";

      public static string FullVersion(IMetadataInfo hma) => $"Crispy {Version} (HMA {hma?.VersionNumber})";

      /// <summary> "/releases/latest" redirects to "/releases/tag/{tag}", or to "/releases" if there are none. </summary>
      public static string VersionFromReleaseUrl(string url) {
         var tag = Uri.UnescapeDataString(url ?? string.Empty).TrimEnd('/').Split('/').Last();
         return tag.StartsWith(TagPrefix) ? tag.Substring(TagPrefix.Length) : null;
      }

      public static bool IsNewer(string published) => published != null && StoredMetadata.NeedVersionUpdate(Version, published);

      public static bool CheckForUpdate() {
         using var client = new HttpClient { Timeout = TimeSpan.FromSeconds(10) };
         using var response = client.GetAsync(ReleaseUrl + "/latest", HttpCompletionOption.ResponseHeadersRead).Result;
         return IsNewer(VersionFromReleaseUrl(response.RequestMessage.RequestUri.AbsoluteUri));
      }
   }
}
