// CarOrder.cs — LS Customs orders the iFruit app sends (cloud file GTA5/car/appsc.json).
// No GTA dependency: the game side is in external/MemoryBridge.cs.
using System;
using System.Collections.Generic;
using System.Globalization;
using System.IO;
using System.Text.RegularExpressions;

namespace IFruitRevival
{
    /// <summary>
    /// One story-mode order from the app's car file. The file looks like
    /// <c>{version:1,"plate":{"9":"4","carPlateText":"ABC"},"sp1_order":{"0":"uid","1":"model",...}}</c>
    /// (not strict JSON: <c>version</c> is unquoted). Order keys are the numbers social_controller.c's func_24
    /// gives each field (1 model, 7/8 colours, 0 uid, ...) plus a few plain names (cost, character).
    /// </summary>
    public sealed class CarOrder
    {
        public static readonly string[] Characters = { "Michael", "Franklin", "Trevor" };

        public int Character;                 // 0 Michael, 1 Franklin, 2 Trevor
        public int Uid;                       // key "0": changes with every new order
        public int Model;                     // key "1": vehicle model hash
        public string PlateText;              // from the file's "plate" block; null when absent
        public int PlateBack;                 // "plate" key "9": plate style 0..5
        public Dictionary<string, string> Fields = new Dictionary<string, string>();

        public string Who => Characters[Character];

        /// <summary>The story orders in an app car file (empty when there are none or the text is not one).</summary>
        public static List<CarOrder> Parse(string text)
        {
            var list = new List<CarOrder>();
            if (string.IsNullOrEmpty(text)) return list;
            string plate = null; int back = 0;
            var pm = Regex.Match(text, "\"plate\"\\s*:\\s*\\{([^}]*)\\}");
            if (pm.Success)
            {
                var p = Pairs(pm.Groups[1].Value);
                if (p.TryGetValue("carPlateText", out var t)) plate = t;
                if (p.TryGetValue("9", out var b)) int.TryParse(b, NumberStyles.Integer, CultureInfo.InvariantCulture, out back);
            }
            foreach (Match m in Regex.Matches(text, "\"sp([0-2])_order\"\\s*:\\s*\\{([^}]*)\\}"))
            {
                var o = new CarOrder { Character = m.Groups[1].Value[0] - '0', Fields = Pairs(m.Groups[2].Value), PlateText = plate, PlateBack = back };
                if (!o.Fields.TryGetValue("0", out var u) || !int.TryParse(u, NumberStyles.Integer, CultureInfo.InvariantCulture, out o.Uid)) continue;
                if (!o.Fields.TryGetValue("1", out var md) || !int.TryParse(md, NumberStyles.Integer, CultureInfo.InvariantCulture, out o.Model) || o.Model == 0) continue;
                list.Add(o);
            }
            return list;
        }

        static Dictionary<string, string> Pairs(string body)
        {
            var d = new Dictionary<string, string>();
            foreach (Match kv in Regex.Matches(body, "\"([^\"]+)\"\\s*:\\s*\"([^\"]*)\""))
                d[kv.Groups[1].Value] = kv.Groups[2].Value;
            return d;
        }
    }

    /// <summary>Uids of the orders LS Customs already applied, kept in a text file so they are never delivered twice.</summary>
    public sealed class CarOrderLedger
    {
        readonly string _path;
        readonly HashSet<int> _done = new HashSet<int>();

        public CarOrderLedger(string path)
        {
            _path = path;
            if (path != null && File.Exists(path))
                foreach (var line in File.ReadAllLines(path))
                    if (int.TryParse(line.Trim(), NumberStyles.Integer, CultureInfo.InvariantCulture, out int u)) _done.Add(u);
        }

        public bool Applied(int uid) => _done.Contains(uid);

        public void MarkApplied(int uid)
        {
            if (!_done.Add(uid) || _path == null) return;
            File.AppendAllText(_path, uid.ToString(CultureInfo.InvariantCulture) + Environment.NewLine);
        }
    }
}
