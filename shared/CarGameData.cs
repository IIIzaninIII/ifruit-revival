// CarGameData.cs — the car file the game used to upload for the iFruit app (cloud GTA5/car/gamesc.json).
// No GTA dependency: the program fills in the game's appUID from memory.
using System.Globalization;
using System.Text;

namespace IFruitRevival
{
    /// <summary>
    /// Builds the "game to app" car file. In story mode social_controller.c would send, once per character,
    /// that character's default car (func_486 with the app's flag, plus the per-model values in func_210),
    /// the appdata block (appUID, discounts) and spUnlocks. None of that runs any more: it waits for
    /// Rockstar's cloud. Without the file the app falls back to a copy built into it that only has
    /// Franklin's Buffalo, so Michael and Trevor never show up.
    ///
    /// Keys are the numbers social_controller's func_24 gives each name, values are strings, like the app's
    /// own copy. Colours are the app's colour indexes (func_485 over the colour table func_409).
    /// </summary>
    public static class CarGameData
    {
        // Values from social_controller.c's func_210: model, carType, engine/brakes/exhaust/wheel/horn/
        // armour/suspension counts, the five horns, price modifier, colour 1 and 2 (-1 when not sent).
        sealed class Car
        {
            public string Block; public int Model; public string Type;
            public int Engine, Brakes, Exhaust, Wheel, Horn, Armour, Suspension;
            public int[] Horns; public float Price; public int Colour1, Colour2;
        }

        static readonly int[] CommonHorns = { 1766676233, -1390777827, -1751761149, 1732399718 };

        static readonly Car[] Cars =
        {
            new Car { Block = "singleplayer0", Model = unchecked((int)0xC3DDFDCE) /* tailgater */, Type = "car",
                      Engine = 5, Brakes = 5, Exhaust = 5, Wheel = 26, Horn = 5, Armour = 6, Suspension = 5,
                      Horns = new[] { 36213993 }, Price = 1f, Colour1 = 84, Colour2 = 16 },
            new Car { Block = "singleplayer1", Model = 0x2BEC3CBE /* buffalo2 */, Type = "sport",
                      Engine = 5, Brakes = 4, Exhaust = 6, Wheel = 26, Horn = 5, Armour = 6, Suspension = 5,
                      Horns = new[] { 1748384362 }, Price = 3.25f, Colour1 = 15, Colour2 = 15 },
            new Car { Block = "singleplayer2", Model = unchecked((int)0xAA699BB6) /* bodhi2 */, Type = "car",
                      Engine = 5, Brakes = 4, Exhaust = 1, Wheel = 26, Horn = 5, Armour = 6, Suspension = 1,
                      Horns = new[] { -1512308941 }, Price = 1f, Colour1 = 103, Colour2 = -1 },
        };

        /// <summary>The file's text. <paramref name="appUid"/> is the game's (app struct slot 272); 0 if unknown.</summary>
        public static string Build(int appUid)
        {
            var sb = new StringBuilder("{");
            foreach (var c in Cars)
            {
                sb.Append('"').Append(c.Block).Append("\":{");
                var f = new Fields(sb);
                f.Add(35, 1);                       // carUnlocked
                f.Add(1, c.Model);                  // carModel
                f.Add(38, 1);                       // tyreSmokeColourEnabled
                f.Add(26, 255); f.Add(27, 255); f.Add(28, 255);
                f.Add(53, c.Type);                  // carType
                f.Add(39, c.Engine); f.Add(40, c.Brakes); f.Add(41, c.Exhaust); f.Add(42, c.Wheel);
                f.Add(43, c.Horn); f.Add(44, c.Armour); f.Add(45, c.Suspension);
                f.Add(16, c.Horns[0]);
                for (int i = 0; i < CommonHorns.Length; i++) f.Add(17 + i, CommonHorns[i]);
                f.Add(52, c.Price.ToString("0.000000", CultureInfo.InvariantCulture)); // carPriceModifier
                f.Add(7, c.Colour1); f.Add(36, 1);  // carColour1, carColour1Unlocked
                if (c.Colour2 >= 0) { f.Add(8, c.Colour2); f.Add(37, 1); }
                sb.Append("},");
            }
            sb.Append("\"appdata\":{");
            var a = new Fields(sb);
            a.Add(65, "1.000000"); a.Add(66, "1.000000"); // spDiscount, mpDiscount: no discount in story mode
            a.Add("appUID", appUid);
            sb.Append("},\"spUnlocks\":{");
            // unlockBitset1/2 and carColoursUnlocked0..5 come from story progress in the game's script;
            // here everything is unlocked.
            var u = new Fields(sb);
            foreach (int k in new[] { 55, 56, 46, 47, 48, 49, 50, 51 }) u.Add(k, -1);
            sb.Append("}}");
            return sb.ToString();
        }

        sealed class Fields
        {
            readonly StringBuilder _sb; bool _first = true;
            public Fields(StringBuilder sb) { _sb = sb; }
            public void Add(int key, int v) => Add(key.ToString(CultureInfo.InvariantCulture), v.ToString(CultureInfo.InvariantCulture));
            public void Add(int key, string v) => Add(key.ToString(CultureInfo.InvariantCulture), v);
            public void Add(string key, int v) => Add(key, v.ToString(CultureInfo.InvariantCulture));
            public void Add(string key, string v)
            {
                if (!_first) _sb.Append(',');
                _first = false;
                _sb.Append('"').Append(key).Append("\":\"").Append(v).Append('"');
            }
        }
    }
}
