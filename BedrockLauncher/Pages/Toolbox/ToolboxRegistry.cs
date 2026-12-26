using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;

namespace BedrockLauncher.Pages.Toolbox
{
    /// <summary>One entry in the toolbox (Ctrl+T).</summary>
    public sealed class ToolboxItem
    {
        public string CategoryJa { get; }
        public string CategoryEn { get; }
        public string NameJa { get; }
        public string NameEn { get; }
        public string DescriptionJa { get; }
        public string DescriptionEn { get; }
        public Action Run { get; }

        public ToolboxItem(string categoryJa, string categoryEn,
                           string nameJa, string nameEn,
                           string descriptionJa, string descriptionEn,
                           Action run)
        {
            CategoryJa = categoryJa ?? string.Empty;
            CategoryEn = categoryEn ?? categoryJa ?? string.Empty;
            NameJa = nameJa ?? string.Empty;
            NameEn = nameEn ?? nameJa ?? string.Empty;
            DescriptionJa = descriptionJa ?? string.Empty;
            DescriptionEn = descriptionEn ?? descriptionJa ?? string.Empty;
            Run = run ?? throw new ArgumentNullException(nameof(run));
        }

        public string Category => ToolboxText.IsJapanese ? CategoryJa : CategoryEn;
        public string Name => ToolboxText.IsJapanese ? NameJa : NameEn;
        public string Description => ToolboxText.IsJapanese ? DescriptionJa : DescriptionEn;

        public bool Matches(string query)
        {
            if (string.IsNullOrWhiteSpace(query)) return true;
            return Contains(NameJa, query) || Contains(NameEn, query) ||
                   Contains(DescriptionJa, query) || Contains(DescriptionEn, query) ||
                   Contains(CategoryJa, query) || Contains(CategoryEn, query);
        }

        private static bool Contains(string text, string query) =>
            !string.IsNullOrEmpty(text) &&
            text.IndexOf(query.Trim(), StringComparison.OrdinalIgnoreCase) >= 0;
    }

    /// <summary>
    /// Static registry for toolbox entries. Other features can add items from
    /// anywhere, e.g. from a [ModuleInitializer] method:
    ///
    ///   [ModuleInitializer]
    ///   internal static void RegisterMyTool() =>
    ///       ToolboxRegistry.Register("カテゴリ", "Category", "名前", "Name",
    ///           "説明", "Description", () => { ... });
    ///
    /// Registration is thread-safe and duplicate names (same category + name)
    /// are ignored so double registration cannot create twin entries.
    /// </summary>
    public static class ToolboxRegistry
    {
        private static readonly object Gate = new object();
        private static readonly List<ToolboxItem> ItemsList = new List<ToolboxItem>();

        /// <summary>Raised after an item is added (UI refresh hook).</summary>
        public static event Action Changed;

        public static void Register(string categoryJa, string categoryEn,
                                    string nameJa, string nameEn,
                                    string descriptionJa, string descriptionEn,
                                    Action run)
        {
            var item = new ToolboxItem(categoryJa, categoryEn, nameJa, nameEn,
                                       descriptionJa, descriptionEn, run);
            lock (Gate)
            {
                if (ItemsList.Any(x => x.CategoryJa == item.CategoryJa && x.NameJa == item.NameJa))
                    return;
                ItemsList.Add(item);
            }
            try { Changed?.Invoke(); } catch { /* a broken listener must not break registration */ }
        }

        /// <summary>Single-language convenience overload.</summary>
        public static void Register(string category, string name, string description, Action run) =>
            Register(category, category, name, name, description, description, run);

        public static IReadOnlyList<ToolboxItem> Items
        {
            get { lock (Gate) return ItemsList.ToList(); }
        }
    }

    /// <summary>Japanese/English string picker for toolbox code (no language files).</summary>
    internal static class ToolboxText
    {
        public static bool IsJapanese =>
            CultureInfo.CurrentUICulture.TwoLetterISOLanguageName
                .Equals("ja", StringComparison.OrdinalIgnoreCase);

        public static string L(string ja, string en) => IsJapanese ? ja : en;
    }
}
