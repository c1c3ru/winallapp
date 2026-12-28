using System;
using System.Linq;

namespace WinAllApp.Core.Services.Atualizacao
{
    /// <summary>Compara versões "de verdade" (2.10 é mais nova que 2.9), inclusive com letras, traços e tamanhos diferentes.</summary>
    public static class VersaoPrograma
    {
        /// <summary>Negativo se a é mais antiga que b, zero se equivalentes ("6.0" = "6.0.0"), positivo se mais nova.</summary>
        public static int Comparar(string a, string b)
        {
            var partesA = Partes(a);
            var partesB = Partes(b);
            for (var i = 0; i < Math.Max(partesA.Length, partesB.Length); i++)
            {
                var r = CompararParte(i < partesA.Length ? partesA[i] : "0", i < partesB.Length ? partesB[i] : "0");
                if (r != 0) return r;
            }
            return 0;
        }

        /// <summary>Verdadeiro só quando as duas versões são conhecidas e a candidata é mais nova que a atual.</summary>
        public static bool EhMaisNova(string candidata, string atual) =>
            Conhecida(candidata) && Conhecida(atual) && Comparar(candidata, atual) > 0;

        /// <summary>"Unknown", "Desconhecido" e vazio não são versões; uma versão tem pelo menos um algarismo.</summary>
        public static bool Conhecida(string versao) => versao != null && versao.Any(c => c >= '0' && c <= '9');

        private static string[] Partes(string versao) =>
            (versao ?? string.Empty).Trim().TrimStart('v', 'V').Split(new[] { '.', '-', '+', '_', ' ' }, StringSplitOptions.RemoveEmptyEntries);

        private static int CompararParte(string a, string b)
        {
            // decimal: há versões com partes longas (ex.: 20240315123456) que não cabem em int.
            var numeroA = decimal.TryParse(a, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var na);
            var numeroB = decimal.TryParse(b, System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var nb);
            if (numeroA && numeroB) return na.CompareTo(nb);
            if (numeroA != numeroB) return numeroA ? 1 : -1; // "1.0" é mais nova que "1.beta"
            return string.Compare(a, b, StringComparison.OrdinalIgnoreCase);
        }
    }
}
