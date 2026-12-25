using System.Collections.Generic;
using System.Linq;
using Newtonsoft.Json.Linq;

namespace RealistikOsu.Performance.Data
{
    /// <summary>
    /// Names the mods of a play the same way for both clients, leaving out settings and the mods that never change its pp.
    /// The score server's mod_combo.ts does the same.
    /// </summary>
    public static class ModCombo
    {
        // Lazer's acronym for each stable mod bit, lowest first.
        private static readonly string[] bit_acronyms =
        {
            "NF", "EZ", "TD", "HD", "HR", "SD", "DT", "RX", "HT", "NC", "FL", "AT", "SO", "AP", "PF", "4K",
            "5K", "6K", "7K", "8K", "FI", "RD", "CN", "DA", "9K", "CO", "1K", "3K", "2K", "SV2", "MR",
        };

        private static readonly string[] without_effect = { "SD", "PF", "CL", "MU", "NS", "AC" };

        public static string OfBits(int mods) => name(bit_acronyms.Where((_, bit) => (mods & (1 << bit)) != 0));

        public static string OfList(string modsJson) => name(JArray.Parse(modsJson).Select(m => (string?)m["acronym"] ?? string.Empty));

        private static string name(IEnumerable<string> acronyms) => string.Join(',', acronyms
            .Except(without_effect)
            .Select(a => a switch { "NC" => "DT", "DC" => "HT", _ => a })
            .Distinct()
            .Order());
    }
}
