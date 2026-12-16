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

        const int Premier = unchecked((int)0x8FB66F9B);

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

        /// <summary>
        /// The file's text. <paramref name="appUid"/> is the game's (app struct slot 272); 0 if unknown.
        /// <paramref name="liveCars"/>[c], when given, is character c's car as the game keeps it for the app
        /// (the 43 slots of Global_114963.f_20127[c], low 32 bits each; LS Customs updates them).
        /// <paramref name="storyCharacters"/>[c] is whether the story has made character c available
        /// (MemoryBridge.StoryCharacters). As in social_controller, an available character whose block is still
        /// empty gets the default car unlocked; an unavailable one stays locked. Without story data a character
        /// is unlocked only once its block has a model. With no game data at all — before the PC is connected —
        /// every character is locked (carUnlocked=0) and the default cars are only a preview.
        /// <paramref name="orderCounts"/>[c] is how many app orders LS Customs applied for character c
        /// (app struct f_285, raised by carmod_shop's func_3003); the app reads it as orderCount_spN and offers
        /// Franklin's order "on the house" only while his count is 0, as the game charges nothing then.
        /// <paramref name="plateCharacter"/> picks whose plate style (car f_23) goes in the "plate" block, as the
        /// game's upload writes it for the character it syncs; without it the app reads style 0 and lists the
        /// plate as changed in every order.
        /// <paramref name="michaelPremier"/> sends the Premier as Michael's default car (MemoryBridge.MichaelDrivesPremier).
        /// </summary>
        public static string Build(int appUid, int[][] liveCars = null, int[] orderCounts = null, int plateCharacter = 1,
                                   bool[] storyCharacters = null, int[] modUnlocks = null, bool michaelPremier = false)
        {
            var sb = new StringBuilder("{");
            bool anyUnlocked = false;
            for (int ci = 0; ci < Cars.Length; ci++)
            {
                var c = Cars[ci];
                sb.Append('"').Append(c.Block).Append("\":{");
                var f = new Fields(sb);
                int[] live = liveCars != null && ci < liveCars.Length ? liveCars[ci] : null;
                bool? story = storyCharacters != null && ci < storyCharacters.Length ? storyCharacters[ci] : (bool?)null;
                if (live != null && live.Length >= 43 && live[0] != 0 && story != false)
                {
                    LiveCar(f, live);
                    anyUnlocked = true;
                    sb.Append("},");
                    continue;
                }
                // The default car social_controller sends (func_486 / func_210): unlocked once the story has
                // made the character available, otherwise a locked preview.
                bool unlocked = story == true;
                anyUnlocked |= unlocked;
                // func_486 swaps Michael's Tailgater for the Premier during part of the story, and func_210
                // has no per-model values for it, so the game sends only these first keys.
                bool premier = ci == 0 && michaelPremier;
                f.Add(35, unlocked ? 1 : 0);        // carUnlocked
                f.Add(1, premier ? Premier : c.Model); // carModel
                f.Add(38, 1);                       // tyreSmokeColourEnabled
                f.Add(26, 255); f.Add(27, 255); f.Add(28, 255);
                if (premier) { sb.Append("},"); continue; }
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
            for (int i = 0; i < 3; i++)                        // orderCount_sp0..2
                a.Add(57 + i, orderCounts != null && i < orderCounts.Length ? orderCounts[i] : 0);
            int[] pc = liveCars != null && plateCharacter >= 0 && plateCharacter < liveCars.Length ? liveCars[plateCharacter] : null;
            if (pc != null && pc.Length >= 43 && pc[0] != 0)
            {
                sb.Append("},\"plate\":{");
                new Fields(sb).Add(9, pc[23]);                // carPlateBack
            }
            sb.Append("},\"spUnlocks\":{");
            // Nothing is unlocked until a character is. Then unlockBitset1/2 carry the story's LS Customs unlocks
            // (modUnlocks, from MemoryBridge.CarModUnlocks; all bits without it) and carColoursUnlocked0..5 all
            // bits: in story mode social_controller unlocks every paint (func_427).
            var u = new Fields(sb);
            int all = anyUnlocked ? -1 : 0;
            u.Add(55, anyUnlocked && modUnlocks != null && modUnlocks.Length > 0 ? modUnlocks[0] : all); // unlockBitset1
            u.Add(56, anyUnlocked && modUnlocks != null && modUnlocks.Length > 1 ? modUnlocks[1] : all); // unlockBitset2
            foreach (int k in new[] { 46, 47, 48, 49, 50, 51 }) u.Add(k, all);
            sb.Append("}}");
            return sb.ToString();
        }

        /// <summary>
        /// The character's current car, field by field as social_controller.c uploads it (the block after
        /// "carUnlocked" in the function that fills singleplayerN from Global_114963.f_20127[c]).
        /// </summary>
        static void LiveCar(Fields f, int[] v)
        {
            f.Add(35, 1);                                   // carUnlocked
            f.Add(1, v[0]);                                 // carModel
            string[] types = { "car", "sport", "suv", "special" };
            f.Add(53, v[39] >= 0 && v[39] < types.Length ? types[v[39]] : "car");
            f.Add(7, v[1]); f.Add(8, v[2]);                 // carColour1, carColour2 (app colour indexes)
            f.Add(10, v[3]);                                // windowTint
            f.Add(9, v[23]);                                // plateBack
            f.Add(11, v[16] != 0 ? 1 : 0);                  // bulletProofTyres
            f.Add(12, v[7]); f.Add(13, v[8]);               // carEngine, carBrakes
            f.Add(14, v[11]);                               // carExhaust
            int wheels = v[10] == 8 || v[10] == 9 ? 31 : v[10] == 11 || v[10] == 12 ? 30 : v[27] - 1; // func_221
            f.Add(15, wheels > 0 ? v[9] % wheels : v[9]);   // carWheel (func_220, without custom tyres)
            f.Add(26, v[4]); f.Add(27, v[5]); f.Add(28, v[6]); // tyre smoke colour
            f.Add(29, v[14]); f.Add(30, v[13]);             // carHorn, carArmour
            f.Add(31, v[17]); f.Add(32, v[12]);             // carTurbo, carSuspension
            f.Add(33, v[15]); f.Add(25, v[18]);             // carXenonLights, tyreSmoke
            f.Add(34, v[10]);                               // carWheelType
            for (int i = 0; i < 7; i++) f.Add(39 + i, v[24 + i]); // engine..suspension counts
            for (int i = 0; i < 5; i++) f.Add(16 + i, v[34 + i]); // carHorn1..5 (f_33 is the array's size)
            float price = System.BitConverter.ToSingle(System.BitConverter.GetBytes(v[31]), 0);
            f.Add(52, price.ToString("0.000000", CultureInfo.InvariantCulture)); // carPriceModifier
            f.Add(36, (v[32] & 1) != 0 ? 1 : 0);            // carColour1Unlocked
            f.Add(37, (v[32] & 2) != 0 ? 1 : 0);            // carColour2Unlocked
            f.Add(72, 3);                                   // newItemUnlocks: both bits in story mode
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
