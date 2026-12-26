using System;
using System.Diagnostics;

namespace JemExtensions
{
    public static class WebExtensions
    {
        public static void LaunchWebLink(string url)
        {
            try
            {
                // Links come from remote feeds: only ever open http/https,
                // never arbitrary protocol handlers or local programs.
                if (!Uri.TryCreate(url, UriKind.Absolute, out Uri uri) ||
                    (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
                {
                    Debug.WriteLine("Refusing to open non-web link: " + url);
                    return;
                }
                var psi = new ProcessStartInfo
                {
                    FileName = uri.AbsoluteUri,
                    UseShellExecute = true
                };
                Process.Start(psi);
            }
            catch (Exception ex)
            {
                Debug.WriteLine(ex);
            }

        }
    }
}
