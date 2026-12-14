// ChopCore.cs — Chop's state + the iFruit app's "Tamagotchi" simulation.
// No GTA dependency: testable outside the game.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text;

namespace IFruitRevival
{
    /// <summary>Tricks that chop.c unlocks per trainingLevel (Global ...f_254.f_3).</summary>
    public static class Tricks
    {
        public const int Max = 4;
        public static readonly string[] Names = { "None", "Sit", "Paw", "Beg", "Pet" };
    }

    /// <summary>
    /// Chop's collars, indexed by the game texture (component 3) that the "collar" key holds.
    /// From libifruit: the app lists them as green, brown, black, white, pink, gold and maps that
    /// order to textures 4, 0, 1, 2, 5, 3. Colors are sampled from the app's collar sprites.
    /// </summary>
    public static class Collars
    {
        public const int Count = 6;
        public const int Default = 4;
        public static readonly string[] Names = { "Brown", "Black", "White", "Gold", "Green", "Pink" };
        public static readonly string[] Colors = { "#8a5a3c", "#26221f", "#ddd6c8", "#d19a1e", "#2f7a2a", "#d04fa8" };
        public static string Name(int texture) =>
            texture >= 0 && texture < Count ? Names[texture] : "Texture " + texture;
    }

    public sealed class ChopState
    {
        // Same names/ranges as the "dog/saveData" block read by social_controller.
        public float Happiness = 50f;     // 0..100  (>66 happy, 33..66 ok, <=33 unhappy and refuses tricks)
        public float Hunger = 50f;        // 0..100  (100 = fed)
        public float Cleanliness = 100f;  // 0..100
        public int TrainingLevel = 0;     // 0..4
        public int Collar = 4;            // texture index of component 3 (game default = 4)
        public int Credits = 100;
        public int TrainingProgress = 0;  // 0..100 within the current level
        public long LastUpdateUnix;       // real clock, for offline decay
        public long Revision;             // bumped on every change -> the game knows when to reapply

        public ChopState Clone() => (ChopState)MemberwiseClone();
    }

    public sealed class ChopRules
    {
        // Original app defaults (social_controller): -1 happiness every 450 s.
        public int HappinessTimerSec = 450;
        public int HappinessDecrement = 1;
        public int HungerTimerSec = 600;
        public int DirtTimerSec = 900;
        public int TrainCost = 15;
        public int[] CollarPrices = { 0, 50, 50, 50, 0, 75, 75, 100, 100, 150, 150, 200, 250, 300, 400, 500 };
    }

    public sealed class ActionResult
    {
        public bool Ok;
        public string Message;
        public static ActionResult Yes(string m) => new ActionResult { Ok = true, Message = m };
        public static ActionResult No(string m) => new ActionResult { Ok = false, Message = m };
    }

    /// <summary>All of the "app" rules. Thread-safe; the HTTP server and the game script share one instance.</summary>
    public sealed class ChopSim
    {
        private readonly object _lock = new object();
        private readonly ChopRules _rules;
        private readonly Func<long> _now;
        private ChopState _s;
        private readonly HashSet<int> _ownedCollars = new HashSet<int> { 4 };

        public int CollarCount = Collars.Count; // the game script updates this with the real texture count

        public ChopSim(ChopState initial, ChopRules rules = null, Func<long> now = null)
        {
            _rules = rules ?? new ChopRules();
            _now = now ?? (() => DateTimeOffset.UtcNow.ToUnixTimeSeconds());
            _s = initial ?? new ChopState();
            if (_s.LastUpdateUnix == 0) _s.LastUpdateUnix = _now();
            _ownedCollars.Add(_s.Collar);
        }

        public IEnumerable<int> OwnedCollars { get { lock (_lock) return new List<int>(_ownedCollars); } }
        public void SetOwned(IEnumerable<int> c) { lock (_lock) foreach (var i in c) _ownedCollars.Add(i); }

        public ChopState Snapshot() { lock (_lock) { Decay(); return _s.Clone(); } }

        /// <summary>Real-time decay (even with the game closed), like the original app.</summary>
        private void Decay()
        {
            long now = _now();
            long dt = now - _s.LastUpdateUnix;
            if (dt <= 0) return;
            int steps = (int)(dt / _rules.HappinessTimerSec);
            if (steps > 0)
            {
                // Hunger and dirt speed up sadness (as in the app: poor care makes him unhappy).
                int mult = (_s.Hunger < 25f ? 2 : 1) + (_s.Cleanliness < 25f ? 1 : 0);
                _s.Happiness = Clamp(_s.Happiness - steps * _rules.HappinessDecrement * mult);
                _s.LastUpdateUnix += (long)steps * _rules.HappinessTimerSec;
                _s.Revision++;
            }
            if (steps > 0)
            {
                float elapsed = (float)steps * _rules.HappinessTimerSec;
                _s.Hunger = Clamp(_s.Hunger - elapsed / _rules.HungerTimerSec);
                _s.Cleanliness = Clamp(_s.Cleanliness - elapsed / _rules.DirtTimerSec);
            }
        }

        public ActionResult Do(string action, int value = 0)
        {
            lock (_lock)
            {
                Decay();
                ActionResult r;
                switch ((action ?? "").ToLowerInvariant())
                {
                    case "feed":
                        if (_s.Hunger >= 95f) { r = No("Chop is full. Overeating makes him unhappy."); _s.Happiness = Clamp(_s.Happiness - 3); break; }
                        _s.Hunger = Clamp(_s.Hunger + 35); _s.Happiness = Clamp(_s.Happiness + 4); _s.Credits += 2;
                        r = Yes("Nom! Chop ate."); break;
                    case "wash":
                        if (_s.Cleanliness >= 90f) { r = No("He's already clean."); break; }
                        _s.Cleanliness = 100f; _s.Happiness = Clamp(_s.Happiness + 3); _s.Credits += 2;
                        r = Yes("Chop is squeaky clean."); break;
                    case "pet":
                        _s.Happiness = Clamp(_s.Happiness + 2); r = Yes("Chop wagged his tail."); break;
                    case "fetch":
                        if (_s.Hunger < 15f) { r = No("He's too hungry to play."); break; }
                        _s.Happiness = Clamp(_s.Happiness + 8); _s.Hunger = Clamp(_s.Hunger - 8);
                        _s.Cleanliness = Clamp(_s.Cleanliness - 5); _s.Credits += 10;
                        r = Yes("He fetched the ball! +10 credits"); break;
                    case "walk":
                        // value = walk minigame medal (0 none, 1 bronze, 2 silver, 3 gold)
                        int medal = Math.Max(0, Math.Min(3, value));
                        _s.Happiness = Clamp(_s.Happiness + 5 + medal * 4); _s.Hunger = Clamp(_s.Hunger - 12);
                        _s.Cleanliness = Clamp(_s.Cleanliness - 15); _s.Credits += 10 + medal * 15;
                        r = Yes("Walk done! +" + (10 + medal * 15) + " credits"); break;
                    case "train":
                        if (_s.TrainingLevel >= Tricks.Max) { r = No("Chop already knows every trick."); break; }
                        if (_s.Happiness <= 66f) { r = No("He must be happy (>66%) to train."); break; }
                        if (_s.Credits < _rules.TrainCost) { r = No("Not enough credits (" + _rules.TrainCost + ")."); break; }
                        _s.Credits -= _rules.TrainCost; _s.TrainingProgress += 25; _s.Hunger = Clamp(_s.Hunger - 5);
                        if (_s.TrainingProgress >= 100)
                        {
                            _s.TrainingProgress = 0; _s.TrainingLevel++;
                            r = Yes("New trick: " + Tricks.Names[_s.TrainingLevel] + "!");
                        }
                        else r = Yes("Training " + Tricks.Names[_s.TrainingLevel + 1] + "… " + _s.TrainingProgress + "%");
                        break;
                    case "buycollar":
                        if (value < 0 || value >= CollarCount) { r = No("Invalid collar."); break; }
                        if (_ownedCollars.Contains(value)) { _s.Collar = value; r = Yes("Collar equipped."); break; }
                        int price = Price(value);
                        if (_s.Credits < price) { r = No("Not enough credits (" + price + ")."); break; }
                        _s.Credits -= price; _ownedCollars.Add(value); _s.Collar = value;
                        r = Yes("Collar bought and equipped."); break;
                    case "chopkilled":
                        // Same as the original: killing Chop resets happiness to zero.
                        _s.Happiness = 0f; r = Yes("Chop got hurt… happiness dropped to zero."); break;
                    default:
                        return No("Unknown action: " + action);
                }
                if (r.Ok || action == "feed") _s.Revision++;
                return r;
            }
        }

        /// <summary>Direct edit (in-game "trainer mode" menu).</summary>
        public void Set(Action<ChopState> edit)
        {
            lock (_lock)
            {
                Decay(); edit(_s);
                _s.Happiness = Clamp(_s.Happiness); _s.Hunger = Clamp(_s.Hunger); _s.Cleanliness = Clamp(_s.Cleanliness);
                _s.TrainingLevel = Math.Max(0, Math.Min(Tricks.Max, _s.TrainingLevel));
                _s.Collar = Math.Max(0, Math.Min(CollarCount - 1, _s.Collar));
                _ownedCollars.Add(_s.Collar);
                _s.Revision++;
            }
        }

        public int Price(int collar) =>
            collar < _rules.CollarPrices.Length ? _rules.CollarPrices[collar] : 500;

        private static ActionResult Yes(string m) => ActionResult.Yes(m);
        private static ActionResult No(string m) => ActionResult.No(m);
        private static float Clamp(float v) => v < 0f ? 0f : (v > 100f ? 100f : v);

        // ---------- JSON (no dependencies) ----------
        public string ToJson(ChopState s, string extra = null)
        {
            var ci = CultureInfo.InvariantCulture;
            var sb = new StringBuilder("{");
            sb.AppendFormat(ci, "\"happiness\":{0:0.##},\"hunger\":{1:0.##},\"cleanliness\":{2:0.##},", s.Happiness, s.Hunger, s.Cleanliness);
            sb.AppendFormat(ci, "\"trainingLevel\":{0},\"trainingProgress\":{1},\"collar\":{2},\"credits\":{3},\"revision\":{4},",
                s.TrainingLevel, s.TrainingProgress, s.Collar, s.Credits, s.Revision);
            sb.AppendFormat(ci, "\"collarCount\":{0},\"trainCost\":{1},", CollarCount, _rules.TrainCost);
            sb.Append("\"owned\":[").Append(string.Join(",", OwnedCollars)).Append("],");
            sb.Append("\"prices\":[");
            for (int i = 0; i < CollarCount; i++) sb.Append(i > 0 ? "," : "").Append(Price(i));
            sb.Append("],\"collarNames\":[");
            for (int i = 0; i < CollarCount; i++) sb.Append(i > 0 ? "," : "").Append('"').Append(Collars.Name(i)).Append('"');
            sb.Append("],\"collarColors\":[");
            for (int i = 0; i < CollarCount; i++) sb.Append(i > 0 ? "," : "").Append('"').Append(i < Collars.Count ? Collars.Colors[i] : "#5b6b80").Append('"');
            sb.Append("],\"tricks\":[");
            for (int i = 0; i <= Tricks.Max; i++) sb.Append(i > 0 ? "," : "").Append('"').Append(Tricks.Names[i]).Append('"');
            sb.Append(']');
            if (!string.IsNullOrEmpty(extra)) sb.Append(',').Append(extra);
            return sb.Append('}').ToString();
        }

        // ---------- Persistence (key=value) ----------
        public void Save(string path)
        {
            var s = Snapshot();
            var ci = CultureInfo.InvariantCulture;
            var lines = new[]
            {
                "happiness=" + s.Happiness.ToString(ci), "hunger=" + s.Hunger.ToString(ci),
                "cleanliness=" + s.Cleanliness.ToString(ci), "trainingLevel=" + s.TrainingLevel,
                "trainingProgress=" + s.TrainingProgress, "collar=" + s.Collar, "credits=" + s.Credits,
                "lastUpdate=" + s.LastUpdateUnix, "owned=" + string.Join(",", OwnedCollars),
            };
            string tmp = path + ".tmp";
            File.WriteAllLines(tmp, lines);
            if (File.Exists(path)) File.Delete(path);
            File.Move(tmp, path);
        }

        public static ChopSim Load(string path, ChopRules rules = null, Func<long> now = null)
        {
            var s = new ChopState();
            var owned = new List<int>();
            if (File.Exists(path))
            {
                var ci = CultureInfo.InvariantCulture;
                foreach (var line in File.ReadAllLines(path))
                {
                    int eq = line.IndexOf('=');
                    if (eq <= 0) continue;
                    string k = line.Substring(0, eq).Trim(), v = line.Substring(eq + 1).Trim();
                    switch (k)
                    {
                        case "happiness": float.TryParse(v, NumberStyles.Float, ci, out s.Happiness); break;
                        case "hunger": float.TryParse(v, NumberStyles.Float, ci, out s.Hunger); break;
                        case "cleanliness": float.TryParse(v, NumberStyles.Float, ci, out s.Cleanliness); break;
                        case "trainingLevel": int.TryParse(v, out s.TrainingLevel); break;
                        case "trainingProgress": int.TryParse(v, out s.TrainingProgress); break;
                        case "collar": int.TryParse(v, out s.Collar); break;
                        case "credits": int.TryParse(v, out s.Credits); break;
                        case "lastUpdate": long.TryParse(v, out s.LastUpdateUnix); break;
                        case "owned":
                            foreach (var p in v.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries))
                                if (int.TryParse(p, out int c)) owned.Add(c);
                            break;
                    }
                }
            }
            var sim = new ChopSim(s, rules, now);
            sim.SetOwned(owned);
            return sim;
        }
    }
}
