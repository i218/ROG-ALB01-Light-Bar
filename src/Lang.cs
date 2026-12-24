// Язык интерфейса: русский или английский. Тексты лежат прямо в коде парами L.T("рус", "eng"),
// чтобы перевод был рядом с местом, где текст показывается. C# 5.
using System.Globalization;

namespace LightBar
{
    public static class L
    {
        // Значения настройки Language
        public const string Auto = "auto", Russian = "ru", English = "en";
        public static readonly string[] Settings = { Auto, Russian, English };

        static volatile bool en = Init();
        static bool Init() { bool e = Resolve(Auto) == English; Msg.English = e; return e; }

        public static bool IsEnglish { get { return en; } }

        /// <summary>auto — по языку интерфейса Windows: русский, если Windows на русском, иначе английский.</summary>
        public static string Resolve(string setting)
        {
            if (setting == Russian || setting == English) return setting;
            return CultureInfo.CurrentUICulture.TwoLetterISOLanguageName == "ru" ? Russian : English;
        }

        public static string Normalize(string setting)
        {
            string s = (setting ?? "").Trim().ToLowerInvariant();
            return s == Russian || s == English ? s : Auto;
        }

        public static void Set(string setting) { en = Resolve(Normalize(setting)) == English; Msg.English = en; }

        public static string T(string ru, string english) { return en ? english : ru; }

        /// <summary>Название варианта настройки для списка в окне.</summary>
        public static string SettingName(string setting)
        {
            if (setting == Russian) return "Русский";
            if (setting == English) return "English";
            return T("Как в Windows", "Same as Windows");
        }
    }
}
