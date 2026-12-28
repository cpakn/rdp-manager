using System.Globalization;

namespace RdpManager
{
    public enum UiLanguage
    {
        /// <summary>Russian on a Russian Windows, English everywhere else.</summary>
        Auto = 0,
        Ru = 1,
        En = 2
    }

    /// <summary>Interface text in two languages, kept side by side where it is used.</summary>
    internal static class L
    {
        private static bool _en = !SystemIsRussian;

        private static bool SystemIsRussian => CultureInfo.InstalledUICulture.TwoLetterISOLanguageName == "ru"
            || CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru";

        public static bool English => _en;

        public static void Use(UiLanguage lang) =>
            _en = lang == UiLanguage.En || (lang == UiLanguage.Auto && !SystemIsRussian);

        public static string T(string ru, string en) => _en ? en : ru;
    }
}
