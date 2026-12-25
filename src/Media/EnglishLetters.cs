using System;
using System.Collections.Generic;
using System.Linq;
using System.Runtime.InteropServices;
using System.Text;

namespace NowPlayingWidget
{
    // Writes lyrics in English letters the way people type them: "mujhko itna bataye koi". Nothing leaves the PC.
    // Indian scripts, Korean and Cyrillic follow the rules below; Windows itself knows Chinese and Greek.
    // Japanese, Arabic, Hebrew and Thai are left alone: their spelling does not say how the words sound.
    class EnglishLetters
    {
        readonly bool ukrainian;

        // Takes the whole song, because one line does not always tell its language.
        public EnglishLetters(string song) { ukrainian = song.IndexOfAny("іїєґІЇЄҐ".ToCharArray()) >= 0 && song.IndexOfAny("ыэъЫЭЪ".ToCharArray()) < 0; }

        public static bool Useful(string song)
        {
            if (song.Any(c => c >= 0x3041 && c <= 0x30FA)) return false; // Japanese: its Chinese signs are read differently
            return song.Any(c => { var k = KindOf(c); return k == Kind.Indian || k == Kind.Korean || k == Kind.Cyrillic || k == Kind.Chinese && Icu(Han) != IntPtr.Zero || k == Kind.Greek && Icu(Greek) != IntPtr.Zero; });
        }

        enum Kind { Other, Indian, Korean, Cyrillic, Chinese, Greek }

        static Kind KindOf(char c)
        {
            if (c >= 0x900 && c < 0xD80) return Kind.Indian;
            if (c >= 0xAC00 && c <= 0xD7A3) return Kind.Korean;
            if (c >= 0x400 && c < 0x530) return Kind.Cyrillic;
            if (c >= 0x3400 && c <= 0x9FFF || c >= 0xF900 && c <= 0xFAFF) return Kind.Chinese;
            if (c >= 0x370 && c < 0x400 || c >= 0x1F00 && c < 0x2000) return Kind.Greek;
            return Kind.Other;
        }

        public string Write(string line)
        {
            line = line.Normalize(NormalizationForm.FormC);
            var text = new StringBuilder();
            for (int i = 0; i < line.Length;)
            {
                var kind = KindOf(line[i]);
                int from = i++;
                // Joiners shape letters inside a word, but are not letters themselves.
                while (i < line.Length && (KindOf(line[i]) == kind || kind == Kind.Indian && (line[i] == '\u200C' || line[i] == '\u200D')) && (kind != Kind.Indian || Script(line[i]) == Script(line[from]) || Script(line[i]) < 0)) i++;
                string part = line.Substring(from, i - from), done;
                switch (kind)
                {
                    case Kind.Indian: done = Indian(part); break;
                    case Kind.Korean: done = Korean(part); break;
                    case Kind.Cyrillic: done = Cyrillic(part); break;
                    case Kind.Chinese: done = ByWindows(Han, part); break;
                    case Kind.Greek: done = ByWindows(Greek, part); break;
                    default: done = Signs(part); break;
                }
                if (kind == Kind.Chinese && text.Length > 0 && char.IsLetterOrDigit(text[text.Length - 1])) text.Append(' ');
                text.Append(done);
                if (kind == Kind.Chinese && i < line.Length && char.IsLetterOrDigit(line[i])) text.Append(' ');
            }
            for (int i = 0; i < text.Length; i++)
                if (char.IsLetter(text[i])) { text[i] = char.ToUpperInvariant(text[i]); break; }
            return text.ToString().Trim();
        }

        // Full-width punctuation, as Chinese has it.
        static string Signs(string s)
        {
            var text = new StringBuilder();
            foreach (char c in s)
                if (c == '\u3000') text.Append(' ');
                else if (c == '\u3001') text.Append(", ");
                else if (c == '\u3002') text.Append(". ");
                else if (c == '\uFF0C') text.Append(", ");
                else if (c > '\uFF00' && c < '\uFF5F') text.Append((char)(c - 0xFEE0));
                else if (c != '\u200B' && c != '\u200C' && c != '\u200D') text.Append(c);
            return text.ToString();
        }

        // ---- Indian scripts ----------------------------------------------------------------------------
        // Unicode lays them all out alike, so one table by position in the block serves nine of them.

        const int Hindi = 0, Bengali = 1, Punjabi = 2, Gujarati = 3, Tamil = 5, Telugu = 6, Kannada = 7, Malayalam = 8;

        static int Script(char c) { return c >= 0x900 && c < 0xD80 ? (c - 0x900) / 0x80 : -1; }

        // Capitals tell sounds apart that are mostly written the same: long vowels, T D N L made with the tongue
        // curled back, and M for "through the nose".
        static readonly string[] Consonants = "k kh g gh ng c ch j jh ny T Th D Dh N t th d dh n nn p ph b bh m y r R l L zh v sh Sh s h".Split(' '); // from 0x15
        static readonly string[] Vowels = "A i I u U ri ri e e e ai o o o au".Split(' '); // signs from 0x3E, letters from 0x06

        struct Sound
        {
            public string S; public bool Vowel, Silent; // Silent: the "a" no sign stands for, which speech often drops
            public Sound(string s, bool vowel, bool silent) { S = s; Vowel = vowel; Silent = silent; }
        }

        // How people write some very common words, whatever the rules say.
        static readonly Dictionary<string, string> HindiWords = new Dictionary<string, string>
        {
            { "यह", "yeh" }, { "वह", "woh" }, { "वो", "wo" }, { "मैंने", "maine" }, { "पाँव", "paon" }, { "गाँव", "gaon" }, { "छाँव", "chhaon" }, { "ज़िन्दगी", "zindagi" }, { "ॐ", "om" },
            { "माँ", "maa" }, { "मां", "maa" }, { "लव", "love" }, { "तूने", "tune" }, { "संगेमरमर", "sangemarmar" }, { "हम्म", "hmm" }, { "मतलबी", "matlabi" }, { "अनकही", "ankahi" }, { "वाला", "wala" }, { "वाले", "wale" }, { "वाली", "wali" }
        };
        static readonly Dictionary<string, string> OtherWords = new Dictionary<string, string>
        {
            { "ਗਿਆ", "gaya" }, { "ਲਿਆ", "leya" }, { "ਪਿਆ", "peya" }, { "ਭੰਗੜਾ", "bhangra" }, { "ਲਾਹੌਰ", "lahore" }, { "ਪੰਜਾਬ", "punjab" }, { "ਪੰਜਾਬੀ", "punjabi" }, { "తెలుగు", "telugu" }, { "ఏ", "ye" }, { "హే", "hey" }, { "ஹே", "hey" }, { "हे", "hey" }, { "ಹೇ", "hey" },
            { "கீதம்", "geetham" }, { "கீதை", "geethai" }, { "சங்கீதம்", "sangeetham" }, { "சங்கீத", "sangeetha" }, { "சீதா", "seetha" }, { "தீபம்", "deepam" }, { "தேவாரம்", "thevaaram" }, { "சந்தோஷம்", "santhosham" }, { "வசந்தம்", "vasantham" }, { "பேபி", "baby" }, { "బేబీ", "baby" }, { "ரவுடி", "rowdy" }, { "రౌడీ", "rowdy" }, { "லவ்", "love" }, { "లవ్", "love" }
        };
        // Tamil has one letter for k and g, for p and b, and so on. These begin with the sound its rules do not give.
        static readonly Dictionary<string, string> TamilStarts = new Dictionary<string, string>
        {
            { "சின்ன", "ch" }, { "செல்ல", "ch" }, { "சென்னை", "ch" }, { "சந்திர", "ch" }, { "பூமி", "b" }, { "பயம", "b" }, { "பாரத", "b" }, { "பொம்ம", "b" },
            { "கீத", "g" }, { "கங்கை", "g" }, { "கிராம", "g" }, { "கோபால", "g" }, { "கோவிந்த", "g" }, { "தேவத", "d" }, { "தேவன", "d" }, { "தேவி", "d" }, { "தேவர", "d" }, { "தேவா", "d" }, { "தீப", "d" }, { "தெய்வ", "d" }, { "சித்திர", "ch" }
        };
        // "be-" (without) is a word of its own, so the sound after it stays.
        static readonly string[] Without = { "बेवफ", "बेखब", "बेख़ब", "बेकर", "बेक़र", "बेरह", "बेसब", "बेबस", "बेशर", "बेहद", "बेमत", "बेपन", "बेपर", "बेवज" };

        // Lyrics often leave out the dot that makes f of "ph" and z of "j". F is the more common one, except in these;
        // z is the rarer one, so only in these.
        static readonly string[] WithPh = { "फिर", "फूल", "फल", "फंस", "फँस", "फैल", "फट", "फूट", "फोड़", "फेर", "फेंक" };
        static readonly string[] WithF = { "फलक", "फिरद", "फिराक", "फिरंग" };
        static readonly string[] WithZ = { "जिंद", "जिन्द", "जरा", "जरूर", "जमान", "जमीन", "जहर", "जुल्फ", "जुबा", "जख्म", "नजर", "नजार", "मंजिल", "मंजूर", "हजार", "आवाज", "अंदाज", "इजहार", "नाराज", "बाजार", "मजा", "रोज", "चीज", "तेज" };

        static string AddDots(string word)
        {
            if (!WithPh.Any(w => word.StartsWith(w, StringComparison.Ordinal)) || WithF.Any(w => word.StartsWith(w, StringComparison.Ordinal))) word = word.Replace("फ", "फ\u093C").Replace("\u093C\u093C", "\u093C");
            if (WithZ.Any(w => word.StartsWith(w, StringComparison.Ordinal))) word = word.Replace("ज", "ज\u093C").Replace("\u093C\u093C", "\u093C");
            return word;
        }

        static string Indian(string word)
        {
            word = word.Replace("\u200C", "").Replace("\u200D", "").Trim('\u0964', '\u0965');
            if (word.Length == 0) return "";
            int script = Script(word[0]);
            string known;
            if (script == Hindi && HindiWords.TryGetValue(word, out known)) return known;
            if (OtherWords.TryGetValue(word, out known)) return known;
            if (script == Bengali && word.StartsWith("ভালবা", StringComparison.Ordinal)) word = "ভালো" + word.Substring(3);
            if (script == Hindi && Without.Any(w => word.StartsWith(w, StringComparison.Ordinal))) return "be" + Indian(word.Substring(2));
            if (script == Hindi) word = AddDots(word);
            var sounds = Read(word, script);
            if (script == Tamil && word.Contains("ஃப")) // how Tamil writes f
                for (int i = sounds.Count - 2; i >= 0; i--)
                    if (sounds[i].S == "h" && sounds[i + 1].S == "p") { sounds[i] = new Sound("f", false, false); sounds.RemoveAt(i + 1); }
            if (script <= Gujarati) DropSilent(sounds, script);
            string text = Spell(sounds, script);
            if (script == Tamil && sounds.Count > 0)
                foreach (var start in TamilStarts)
                    if (word.StartsWith(start.Key, StringComparison.Ordinal)) return start.Value + text.Substring(sounds[0].S == "t" ? 2 : 1);
            if (script >= Telugu && text.StartsWith("sree")) text = "sri" + text.Substring(4); // srivalli
            // "We" is written hum, also in humsafar and humdum, but hamara and hamla.
            if (script == Hindi && word.StartsWith("हम", StringComparison.Ordinal) && (word.Length == 2 || word[2] >= 0x915 && word[2] <= 0x939 && word[2] != 'ल')) text = "hum" + text.Substring(3);
            return text;
        }

        static List<Sound> Read(string word, int script)
        {
            var all = new List<Sound>();
            for (int i = 0; i < word.Length; i++)
            {
                int at = (word[i] - 0x900) % 0x80, next = i + 1 < word.Length ? (word[i + 1] - 0x900) % 0x80 : -1;
                if (at >= 0x15 && at <= 0x39)
                {
                    string s = Consonants[at - 0x15];
                    if (next == 0x3C) // a dot below makes another sound of it
                    {
                        s = s == "k" ? "q" : s == "g" ? "gh" : s == "j" ? "z" : s == "ph" ? "f" : s == "D" ? (script == Hindi ? "d" : "r") : s == "Dh" ? (script == Hindi ? "dh" : "rh") : s == "y" ? "Y" : s == "s" ? "sh" : s;
                        i++;
                        next = i + 1 < word.Length ? (word[i + 1] - 0x900) % 0x80 : -1;
                    }
                    // In Bengali a b under another consonant is silent at the start of a word and a w inside it.
                    if (script == Bengali && at == 0x2C && i >= 2 && (word[i - 1] - 0x900) % 0x80 == 0x4D && all.Count > 0 && "m b r l".IndexOf(all[all.Count - 1].S, StringComparison.Ordinal) < 0)
                    {
                        if (all.Count > 1) all.Add(new Sound("w", false, false));
                    }
                    else all.Add(new Sound(s, false, false));
                    if (next == 0x4D)
                    {
                        i++;
                        if (script == Malayalam && i + 1 == word.Length && all[all.Count - 1].S != "y") all.Add(new Sound("u", true, false));
                    }
                    else if (next < 0x3E || next > 0x4C) all.Add(new Sound("a", true, true));
                }
                else if (at == 0x5C && script == Punjabi) { all.Add(new Sound("d", false, false)); if (next < 0x3E || next > 0x4D) all.Add(new Sound("a", true, true)); }
                else if (at == 5) all.Add(new Sound("a", true, false));
                else if (at >= 6 && at <= 0x14) all.Add(new Sound(Vowels[at - 6], true, false));
                else if (at >= 0x3E && at <= 0x4C) all.Add(new Sound(at < 0x44 ? Vowels[at - 0x3E] : at == 0x44 ? "ri" : Vowels[at - 0x3E], true, false));
                else if (at == 1 || at == 2 || at == 0x70 && script == Punjabi) all.Add(new Sound("M", false, false));
                else if (at == 3 && (next < 0 || script != Hindi)) all.Add(new Sound("h", false, false));
                else if (at == 0x71 && script == Punjabi && next >= 0x15 && next <= 0x39 && (next != 0x1A || i + 2 < word.Length) && !Consonants[next - 0x15].EndsWith("h")) all.Add(new Sound(Consonants[next - 0x15].Substring(0, 1), false, false)); // doubles the next one
                else if (at == 0x4E && script == Bengali) all.Add(new Sound("t", false, false));
                else if (at >= 0x7A && script == Malayalam) all.Add(new Sound(new[] { "N", "n", "r", "l", "L", "k" }[at - 0x7A], false, false));
                else if (at >= 0x66 && at <= 0x6F) all.Add(new Sound(((char)('0' + at - 0x66)).ToString(), false, false));
            }
            return all;
        }

        // Hindi and its neighbours write "mujhako" and "dila" but say "mujhko" and "dil".
        static void DropSilent(List<Sound> s, int script)
        {
            if (script == Punjabi) // "pahili", "shahir", "kahi" are said pehli, shehar, keh
                for (int i = 0; i + 2 < s.Count; i++)
                    if (s[i].Silent && s[i + 1].S == "h" && s[i + 2].S == "i" && !(i + 3 < s.Count && s[i + 3].Vowel))
                    {
                        s[i] = new Sound("e", true, false);
                        if (i + 5 == s.Count && s[i + 4].Silent) s[i + 2] = new Sound("a", true, false); // before one last consonant
                        else s.RemoveAt(i + 2);
                    }
            if (script == Punjabi) // a doubled sound before another consonant is written once: lagdi
                for (int i = s.Count - 2; i >= 3; i--)
                    if (s[i].Silent && s[i - 1].S == s[i - 2].S && !s[i - 1].Vowel && s[i - 3].Vowel && !s[i + 1].Vowel && s[i + 1].S != "M" && i + 2 < s.Count && s[i + 2].Vowel) { s.RemoveAt(i); s.RemoveAt(i - 2); i--; }
            int n = s.Count;
            bool closed = false; // the word ends in a consonant
            if (n > 2 && s[n - 1].Silent)
            {
                bool pair = n > 3 && !s[n - 3].Vowel && s[n - 3].S != "M";
                string last = s[n - 2].S, before = s[n - 3].S;
                bool stays = pair && (script == Bengali || last == "y" || last == "v" || last == "r" && (before == "t" || before == "d"));
                if (!stays) { s.RemoveAt(n - 1); closed = true; }
            }
            Func<int, bool> drops = i =>
                s[i].Silent && i >= 2 && i + 2 < s.Count && !s[i - 1].Vowel && s[i - 1].S != "M" && (s[i - 2].Vowel || s[i - 2].S == "M" && script != Bengali && i > 2 && "AIUeo".Contains(s[i - 3].S)) && !s[i + 1].Vowel && s[i + 1].S != "M" && s[i + 2].Vowel
                && !(s[i + 1].S == "r" && s[i + 2].S == "i" && i + 3 < s.Count && s[i + 3].S == "y") // kesariya
                && !(script == Bengali && s[i - 2].S == "a" && !(i + 3 == s.Count && s[i + 2].S == "e")); // cholte, but kokhono
            int c = s.Count;
            bool withKar = c > 5 && s[c - 3].S == "k" && s[c - 2].S == "a" && s[c - 1].S == "r"; // samajh-kar
            bool plural = script == Hindi && c > 2 && s[c - 1].S == "M" && (s[c - 2].S == "e" || s[c - 2].S == "o"); // dhadkan-ein
            if (closed && !withKar || plural) { for (int i = 2; i < s.Count; i++) if (drops(i)) s.RemoveAt(i); } // ham-safar
            else for (int i = s.Count - 1; i >= 2; i--) if (drops(i)) s.RemoveAt(i); // baras-na
        }

        static string Spell(List<Sound> s, int script)
        {
            bool south = script >= Tamil;
            Func<string, bool> flows = x => x == "y" || x == "r" || x == "l" || x == "L" || x == "zh";
            int vowels = s.Count(x => x.Vowel), n = s.Count;
            var text = new StringBuilder();
            for (int i = 0; i < n; i++)
            {
                string now = s[i].S, before = i > 0 ? s[i - 1].S : "", next = i + 1 < n ? s[i + 1].S : "";
                bool vowelBefore = i > 0 && s[i - 1].Vowel, vowelNext = i + 1 < n && s[i + 1].Vowel, last = i + 1 == n;
                bool within = !south && script != Bengali && i > 0 && !last && !vowelNext && !(next == "M" && i + 2 == n); // zameen, doonga
                bool drawn = vowels == 1 && !last || south && (!last || vowels == 1); // written long: naam, hoon, jeet
                // After these a doubled sound is written once: paarthen, maruvaarthai.
                if (script == Tamil && now == next && flows(before) && !s[i].Vowel) continue;
                bool softened = script == Tamil && flows(before) && vowelNext; // vaazhga, seidhaai
                switch (now)
                {
                    case "a":
                        text.Append(script == Bengali ? "o" : !south && next == "h" && !s.Take(i).Any(x => x.Vowel) && (i + 2 == n || s[i].Silent && s[i + 2].Silent || !s[i + 2].Vowel && s[i + 2].S != "m") ? "e" : "a"); // kehna, reh, behan
                        break;
                    case "A": text.Append(drawn || i == 0 && script != Bengali || within && script != Gujarati && (i + 2 == n || !s.Take(i).Any(x => x.Vowel)) ? "aa" : "a"); break; // saara, hazaar, but banane
                    case "i":
                        if (script == Punjabi && next == "A") text.Append(vowelBefore ? "y" : i == 0 ? "iy" : "y"); // pyaar, hoya
                        else text.Append("i");
                        break;
                    case "I": text.Append(vowelBefore && before == "a" && !south ? "yi" : drawn || within ? "ee" : script == Punjabi && next == "A" ? "iy" : "i"); break;
                    case "U": text.Append((drawn || within && !vowelBefore) && !((script == Punjabi || script == Gujarati) && next == "M" && i + 2 == n) ? "oo" : "u"); break;
                    case "e":
                        text.Append(!south && script != Bengali && (before == "a" || before == "A" || before == "i" || before == "I" || before == "o") ? "ye" : "e"); // lagaye
                        if (script == Hindi && next == "M" && i + 2 == n) text.Append('i'); // mein, aankhein
                        break;
                    case "M":
                        if ((script == Punjabi || script == Gujarati) && last && (before == "U" || before == "u")) break; // nu
                        text.Append(last ? (south ? "m" : "n") : next.StartsWith("p") || next.StartsWith("b") || next == "m" || south && "hsvyr".IndexOf(next[0]) >= 0
                            || script >= Telugu && (next == "l" || next == "t" && i + 3 == n && s[i + 2].S == "o" && vowels > 2) ? "m" : "n"); // samsaaram, lokamlo, praanamtho, but entho
                        break;
                    case "ri": text.Append(script == Telugu && before != "k" || script == Kannada && before != "k" ? "ru" : "ri"); break; // hrudayam, but krishna
                    case "v":
                        text.Append(!south && (next == "A" || next == "a" && (i == 0 || before == "A") || i > 0 && !vowelBefore && before != "M" && !(next == "a" && (before == "r" || before == "l")) && (next == "A" || next == "a" || next == "o")) || south && (before == "s" || before == "sh") ? "w" : "v");
                        break;
                    case "y":
                        text.Append(script == Bengali && (i == 0 || vowelBefore || before == "r") ? "j" : script == Tamil && !vowelNext && vowelBefore && before != "i" && before != "ai" ? "i" : "y"); // deivam, pogiraai
                        break;
                    case "s": text.Append(script == Bengali && (i == 0 || vowelBefore) && (vowelNext || last) ? "sh" : "s"); break; // bhalobashi
                    case "o":
                        if (script == Bengali && vowelBefore && next == "Y") { text.Append("w"); i++; } // hawa
                        else text.Append("o");
                        break;
                    case "Y": text.Append("y"); break;
                    case "au": text.Append(south ? "ou" : "au"); break; // mounam
                    case "j":
                        if (next == "ny") { text.Append(south ? "gn" : "gy"); i++; } else text.Append("j");
                        break;
                    case "c":
                        text.Append(script == Tamil ? (next == "c" ? "" : before == "c" || before == "R" ? "ch" : before == "ny" ? "j" : i == 0 || vowelBefore || before == "m" ? "s" : "ch") : south && next == "c" ? "c" : "ch");
                        break;
                    case "ch": text.Append(before == "c" ? "h" : last ? "ch" : "chh"); break; // achha, kuch, chhod
                    case "k":
                        text.Append(script == Tamil && (vowelBefore && vowelNext || before == "ng" || before == "nn" || before == "N" || softened) ? "g" : "k");
                        break;
                    case "p":
                        text.Append(script == Tamil && (vowelBefore && vowelNext || before == "m" || before == "n" || before == "nn" || before == "N") ? "b" : "p");
                        break;
                    case "T":
                        text.Append((script == Tamil || script == Malayalam) && (vowelBefore && vowelNext || before == "N") || script == Tamil && i == 0 ? "d" : "t");
                        break;
                    case "t":
                        text.Append(script == Tamil && next == "t" ? "" : script == Tamil && (vowelBefore && vowelNext || before == "n" || softened && before == "y") ? "dh" : script >= Tamil && next != "t" ? "th" : "t");
                        break;
                    case "R":
                        if (next == "R" && (script == Tamil || script == Malayalam)) { text.Append(script == Tamil ? "tr" : "tt"); i++; }
                        else text.Append(before == "nn" && script == Tamil ? "dr" : before == "n" && script == Malayalam ? "t" : "r");
                        break;
                    case "ny": text.Append(vowelNext && south ? "ny" : "n"); break;
                    case "sh": text.Append(south && (next == "r" || next == "v") || script == Telugu && i > 0 ? "s" : "sh"); break; // sri, chesaave, but shiva
                    case "ng": text.Append(last ? "ng" : "n"); break;
                    case "nn": text.Append("n"); break;
                    default: text.Append(now == "Sh" ? "sh" : now.ToLowerInvariant()); break;
                }
            }
            return text.ToString();
        }

        // ---- Korean ------------------------------------------------------------------------------------
        // Spelled as it sounds: neighbouring consonants change each other.

        static readonly string[] First = "g kk n d tt r m b pp s ss - j jj ch k t p h".Split(' ');
        static readonly string[] Middle = "a ae ya yae eo e yeo ye o wa wae oe yo u wo we wi yu eu ui i".Split(' ');
        // How each ending sounds by itself: 28 of them, "-" for none.
        static readonly string[] Last = "- k k k n n n t l k m l l l p l m p p t t ng t t k t p t".Split(' ');
        // Before a vowel the ending moves over: what stays behind, and what the next syllable starts with.
        static readonly int[] Stays = { 0, 0, 0, 1, 0, 4, 0, 0, 0, 8, 8, 8, 8, 8, 8, 0, 0, 0, 17, 0, 0, 21, 0, 0, 0, 0, 0, 0 };
        static readonly int[] Moves = { 11, 0, 1, 9, 2, 12, 2, 3, 5, 0, 6, 7, 9, 16, 17, 5, 6, 7, 9, 9, 10, 11, 12, 14, 15, 16, 17, 11 };

        static string Korean(string word)
        {
            var text = new StringBuilder();
            string start = First[(word[0] - 0xAC00) / 588];
            for (int i = 0; i < word.Length; i++)
            {
                int code = word[i] - 0xAC00, end = code % 28;
                text.Append(start == "-" ? "" : start).Append(Middle[code % 588 / 28]);
                if (i + 1 == word.Length) { if (end > 0) text.Append(Last[end]); break; }
                int next = (word[i + 1] - 0xAC00) / 588, vowel = (word[i + 1] - 0xAC00) % 588 / 28;
                if (next == 11)
                {
                    int moved = Moves[end];
                    if (vowel == 20 && (moved == 3 || moved == 16)) moved = moved == 3 ? 12 : 14; // gachi
                    end = Stays[end]; next = moved;
                }
                else if (next == 18 && end > 0) // h makes the ending breathy
                {
                    string s = Last[end];
                    if (end == 22 || end == 5) { next = 14; end = end == 5 ? 4 : 0; }
                    else if (s == "k" || s == "t" || s == "p") { next = s == "k" ? 15 : s == "p" ? 17 : vowel == 20 ? 14 : 16; end = end == 9 ? 8 : 0; }
                    else if (end == 11) { next = 17; end = 8; }
                }
                else if (end == 27 || end == 6 || end == 15)
                {
                    int rest = end == 6 ? 4 : end == 15 ? 8 : 0;
                    if (next == 0 || next == 3 || next == 12) { next = next == 0 ? 15 : next == 3 ? 16 : 14; end = rest; }
                    else if (next == 9) { next = 10; end = rest; }
                    else if (next == 2 && end == 27) end = 4;
                }
                string coda = Last[end], onset = First[next];
                if (onset == "n" || onset == "m" || onset == "r")
                {
                    if (coda == "k" || coda == "t" || coda == "p")
                    {
                        coda = coda == "k" ? "ng" : coda == "t" ? "n" : "m";
                        if (onset == "r") onset = "n";
                    }
                    else if (coda == "l" && onset != "m" || coda == "n" && onset == "r") coda = onset = "l";
                    else if ((coda == "m" || coda == "ng") && onset == "r") onset = "n";
                }
                if (coda != "-") text.Append(coda);
                start = onset;
            }
            return text.ToString();
        }

        // ---- Cyrillic ----------------------------------------------------------------------------------

        static readonly Dictionary<char, string> CyrillicLetters = Pairs("а a б b в v г g д d е e ё yo ж zh з z и i й y к k л l м m н n о o п p р r с s т t у u ф f х kh ц ts ч ch ш sh щ shch ъ - ы y ь - э e ю yu я ya "
            + "і i ї yi є ye ґ g ј j љ lj њ nj ђ dj ћ c џ dz ў w қ q ә a ң ng ғ g ү u ұ u һ h ө o ѓ gj ќ kj ѕ dz");

        static Dictionary<char, string> Pairs(string s)
        {
            var p = s.Split(' ');
            var all = new Dictionary<char, string>();
            for (int i = 0; i + 1 < p.Length; i += 2) all[p[i][0]] = p[i + 1] == "-" ? "" : p[i + 1];
            return all;
        }

        string Cyrillic(string word)
        {
            var text = new StringBuilder();
            for (int i = 0; i < word.Length; i++)
            {
                char c = char.ToLowerInvariant(word[i]), before = i > 0 ? char.ToLowerInvariant(word[i - 1]) : ' ';
                string s;
                if (!CyrillicLetters.TryGetValue(c, out s)) { text.Append(word[i]); continue; }
                if (ukrainian) s = c == 'и' ? "y" : c == 'г' ? "h" : s;
                else if (c == 'е' && (i == 0 || "аеёиоуыэюяьъй".IndexOf(before) >= 0)) s = "ye"; // moye
                else if (c == 'й' && before == 'ы' && i + 1 == word.Length) s = ""; // krasivy
                text.Append(char.IsUpper(word[i]) && s.Length > 0 ? char.ToUpperInvariant(s[0]) + s.Substring(1) : s);
            }
            return text.ToString();
        }

        // ---- Chinese and Greek, by the language library in Windows 10 (1903) and later ---------------------

        const string Han = "Han-Latin; Latin-ASCII", Greek = "Greek-Latin/UNGEGN; Latin-ASCII";
        static readonly Dictionary<string, IntPtr> icu = new Dictionary<string, IntPtr>();

        [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        static extern IntPtr utrans_openU(string id, int idLength, int direction, IntPtr rules, int rulesLength, IntPtr parseError, ref int error);
        [DllImport("icu.dll", CharSet = CharSet.Unicode, CallingConvention = CallingConvention.Cdecl)]
        static extern void utrans_transUChars(IntPtr t, [In, Out] char[] text, ref int length, int capacity, int start, ref int limit, ref int error);

        static IntPtr Icu(string id)
        {
            IntPtr t;
            if (icu.TryGetValue(id, out t)) return t;
            int error = 0;
            try { t = utrans_openU(id, -1, 0, IntPtr.Zero, 0, IntPtr.Zero, ref error); }
            catch (DllNotFoundException) { }
            catch (EntryPointNotFoundException) { }
            return icu[id] = error > 0 ? IntPtr.Zero : t;
        }

        static string ByWindows(string id, string s)
        {
            var t = Icu(id);
            if (t == IntPtr.Zero) return s;
            var text = new char[s.Length * 12 + 32];
            s.CopyTo(0, text, 0, s.Length);
            int length = s.Length, limit = s.Length, error = 0;
            utrans_transUChars(t, text, ref length, text.Length, 0, ref limit, ref error);
            return error > 0 ? s : new string(text, 0, length);
        }
    }
}
