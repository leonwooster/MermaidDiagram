using System;

namespace MermaidDiagramApp.Services
{
    /// <summary>
    /// Real package folder paths (C6). Null members mean the WinRT call failed.
    /// </summary>
    public sealed record PackagedFolders(string? InstalledPath, string? LocalFolder, string? TemporaryFolder, string? Error);

    /// <summary>
    /// The only WinRT seam for storage (G10): <c>Package.Current.InstalledLocation</c> and
    /// <c>ApplicationData.Current.LocalFolder/TemporaryFolder</c>. Called by <see cref="AppStoragePaths.Current"/>
    /// only when <see cref="PackageIdentity.Current"/> reports package identity; never referenced by tests.
    /// </summary>
    public static class WinRtPackagedFolders
    {
        /// <summary>
        /// Returns the three package folders; each failure is isolated and recorded in <see cref="PackagedFolders.Error"/>. Never throws.
        /// </summary>
        public static PackagedFolders TryGet()
        {
            string? installed = null, local = null, temp = null, error = null;

            try
            {
                installed = Windows.ApplicationModel.Package.Current.InstalledLocation.Path;
            }
            catch (Exception ex)
            {
                error = Append(error, "InstalledLocation: " + ex.Message);
            }

            try
            {
                local = Windows.Storage.ApplicationData.Current.LocalFolder.Path;
            }
            catch (Exception ex)
            {
                error = Append(error, "LocalFolder: " + ex.Message);
            }

            try
            {
                temp = Windows.Storage.ApplicationData.Current.TemporaryFolder.Path;
            }
            catch (Exception ex)
            {
                error = Append(error, "TemporaryFolder: " + ex.Message);
            }

            return new PackagedFolders(installed, local, temp, error);
        }

        private static string Append(string? existing, string message) =>
            string.IsNullOrEmpty(existing) ? message : existing + "; " + message;
    }
}
