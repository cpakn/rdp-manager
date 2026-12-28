using System.Globalization;

namespace RdpManagerSetup
{
    /// <summary>Installer text: Russian on a Russian Windows, English everywhere else.</summary>
    internal static class L
    {
        public static bool English =
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName != "ru" &&
            CultureInfo.InstalledUICulture.TwoLetterISOLanguageName != "ru";

        public static string T(string ru, string en) => English ? en : ru;
    }
}
