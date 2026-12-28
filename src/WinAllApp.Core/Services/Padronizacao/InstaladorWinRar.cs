using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WinAllApp.Core.Services.Padronizacao
{
    /// <summary>
    /// Tópico 2: o manual manda copiar a pasta do WinRAR do servidor de arquivos para o disco local e só então rodar o
    /// instalador. A pasta inteira é copiada porque o instalador do WinRAR instala sozinho a licença (rarreg.key)
    /// quando ela está ao lado dele.
    /// </summary>
    public static class InstaladorWinRar
    {
        /// <summary>Downloads Públicos\WinAllApp\WinRAR (C:\Users\Public\Downloads\WinAllApp\WinRAR).</summary>
        public static string PastaLocalPadrao()
        {
            var publico = Environment.GetEnvironmentVariable("PUBLIC");
            if (string.IsNullOrEmpty(publico))
                publico = Path.GetDirectoryName(Environment.GetFolderPath(Environment.SpecialFolder.CommonDocuments));
            if (string.IsNullOrEmpty(publico)) publico = AppDomain.CurrentDomain.BaseDirectory;
            return Path.Combine(publico, "Downloads", "WinAllApp", "WinRAR");
        }

        /// <summary>
        /// Escolhe o instalador entre os .exe da pasta: num Windows de 64 bits, prefere o que tem "x64" no nome;
        /// num de 32 bits, descarta esses. Entre vários, fica o de maior nome (versão mais nova, ex.: winrar-x64-701br).
        /// Null quando não há instalador que sirva.
        /// </summary>
        public static string Escolher(IEnumerable<string> arquivos, bool sistema64Bits)
        {
            var candidatos = arquivos
                .Where(a => string.Equals(Path.GetExtension(a), ".exe", StringComparison.OrdinalIgnoreCase))
                .Where(a => PareceWinRar(NomeDoArquivo(a)))
                .ToList();
            var de64 = candidatos.Where(a => Eh64Bits(NomeDoArquivo(a))).ToList();
            var de32 = candidatos.Except(de64).ToList();
            var preferidos = sistema64Bits ? (de64.Count > 0 ? de64 : de32) : de32;
            return preferidos.OrderByDescending(a => NomeDoArquivo(a), StringComparer.OrdinalIgnoreCase).FirstOrDefault();
        }

        /// <summary>"WinRar.exe", "winrar-x64-701br.exe", "wrar701br.exe" (nome do instalador de 32 bits).</summary>
        private static bool PareceWinRar(string nome)
        {
            var normalizado = PapeisDeParede.Normalizar(Path.GetFileNameWithoutExtension(nome));
            return normalizado.StartsWith("winrar", StringComparison.Ordinal) || normalizado.StartsWith("wrar", StringComparison.Ordinal);
        }

        /// <summary>"x64", "amd64", "64bit", "64-bit"; "x32-640br" (versão 6.40 de 32 bits) não conta.</summary>
        private static bool Eh64Bits(string nome) =>
            Regex.IsMatch(Path.GetFileNameWithoutExtension(nome), @"(x64|amd64|(^|[^0-9])64[ _-]?bits?)", RegexOptions.IgnoreCase);

        /// <summary>Último trecho do caminho, aceitando \ e / (caminhos UNC também nos testes fora do Windows).</summary>
        private static string NomeDoArquivo(string caminho)
        {
            var limpo = caminho ?? string.Empty;
            return limpo.Substring(limpo.LastIndexOfAny(new[] { '\\', '/' }) + 1);
        }

        /// <summary>Copia a pasta para o disco local fora da thread da tela e desiste se a rede não responder.</summary>
        public static async Task<string> CopiarAsync(string pastaRede, string pastaLocal, bool sistema64Bits,
            TimeSpan timeout, CancellationToken cancelamento)
        {
            var copia = Task.Run(() => Copiar(pastaRede, pastaLocal, sistema64Bits), cancelamento);
            var limite = Task.Delay(timeout, cancelamento);
            if (await Task.WhenAny(copia, limite).ConfigureAwait(false) != copia)
            {
                cancelamento.ThrowIfCancellationRequested();
                _ = copia.ContinueWith(t => { _ = t.Exception; }, TaskScheduler.Default);
                throw new TimeoutException($"A pasta do WinRAR não respondeu em {timeout.TotalSeconds:0} s: {pastaRede}");
            }
            return await copia.ConfigureAwait(false);
        }

        /// <summary>Copia a pasta inteira (com subpastas) e devolve o caminho local do instalador escolhido.</summary>
        public static string Copiar(string pastaRede, string pastaLocal, bool sistema64Bits)
        {
            if (!Directory.Exists(pastaRede))
                throw new DirectoryNotFoundException("Pasta do WinRAR não encontrada: " + pastaRede);

            var instaladorRede = Escolher(Directory.GetFiles(pastaRede), sistema64Bits)
                ?? throw new FileNotFoundException("Não há instalador do WinRAR" + (sistema64Bits ? "" : " de 32 bits") + " em " + pastaRede);

            CopiarPasta(pastaRede, pastaLocal);
            return Path.Combine(pastaLocal, Path.GetFileName(instaladorRede));
        }

        private static void CopiarPasta(string origem, string destino)
        {
            Directory.CreateDirectory(destino);
            foreach (var arquivo in Directory.GetFiles(origem))
                File.Copy(arquivo, Path.Combine(destino, Path.GetFileName(arquivo)), overwrite: true);
            foreach (var pasta in Directory.GetDirectories(origem))
                CopiarPasta(pasta, Path.Combine(destino, Path.GetFileName(pasta)));
        }
    }
}
