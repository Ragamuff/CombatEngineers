using System.Reflection;
using Keen.VRage.Library.Collections.Readers;
using Keen.VRage.Library.Localization;
using Keen.VRage.Library.Utils;
using SE2Core;

namespace SE2CombatEngineers.Game;

/// <summary>Adds the names and descriptions of ModeTexts to the texts of the game, which otherwise warns about every one it doesn't know.</summary>
internal static class Texts
{
    /// <summary>Where the game has its texts, and in there those of its own language.</summary>
    public static FieldInfo? Source, Loaded;

    private static Dictionary<StringId, ContentText>? _with;
    private static int _from;

    /// <summary>Before the definitions of worlds are read.</summary>
    public static void Add()
    {
        if (Source?.GetValue(Singleton<TextManager>.Instance) is not LocalizationPackage package || Loaded?.GetValue(package) is not Dictionary<StringId, ContentText> texts)
            return;
        int added = ModeTexts.All.Count(t => texts.TryAdd(t.Key, TextOf(t.Value)));
        if (added > 0)
            Log.Write($"{added} names and descriptions added to the game's texts.");
    }

    /// <summary>Whenever the game asks which texts there are, to check its definitions.</summary>
    public static void OnList(ref DictionaryReader<StringId, ContentText> texts)
    {
        lock (ModeTexts.All)
        {
            if (_with == null || _from != texts.Count)
            {
                var with = new Dictionary<StringId, ContentText>();
                foreach (var (key, text) in texts)
                    with[key] = text;
                foreach (var (key, text) in ModeTexts.All)
                    with.TryAdd(key, TextOf(text));
                (_with, _from) = (with, texts.Count);
            }
            texts = _with;
        }
    }

    private static ContentText TextOf(string text) => new() { Text = text, ContentId = "BlockNames" };
}
