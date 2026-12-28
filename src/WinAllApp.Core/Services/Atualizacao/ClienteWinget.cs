using System;
using System.Collections.Generic;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;

namespace WinAllApp.Core.Services.Atualizacao
{
    /// <summary>
    /// Consultas ao winget. A saída é traduzida conforme o idioma do Windows, então a leitura se apoia só no que não muda:
    /// a linha de traços dos cabeçalhos e o id do pacote.
    /// </summary>
    public sealed class ClienteWinget
    {
        private const string Comuns = " --exact --source winget --accept-source-agreements --disable-interactivity";
        private static readonly TimeSpan TimeoutConsulta = TimeSpan.FromMinutes(2);
        private static readonly TimeSpan TimeoutDownload = TimeSpan.FromMinutes(60);

        private readonly IExecutorConsole _console;
        private readonly string _winget;

        public ClienteWinget(IExecutorConsole console, string caminhoWinget)
        {
            _console = console ?? throw new ArgumentNullException(nameof(console));
            _winget = caminhoWinget;
        }

        /// <summary>Versão mais nova publicada, ou null se o pacote não existe (mais) no winget.</summary>
        public async Task<string> VersaoMaisNovaAsync(string id, CancellationToken cancelamento)
        {
            var r = await RodarAsync($"show --id {id} --versions" + Comuns, TimeoutConsulta, cancelamento).ConfigureAwait(false);
            return r.Codigo == 0 ? LerVersaoMaisNova(r.Saida) : null;
        }

        /// <summary>
        /// Versão instalada neste PC; "" quando está instalado mas a versão é desconhecida; null quando não está instalado.
        /// </summary>
        public async Task<string> VersaoInstaladaAsync(string id, CancellationToken cancelamento)
        {
            var r = await RodarAsync($"list --id {id}" + Comuns, TimeoutConsulta, cancelamento).ConfigureAwait(false);
            return r.Codigo == 0 ? LerVersaoInstalada(r.Saida, id) : null;
        }

        /// <summary>Baixa o instalador para uma pasta local. O próprio winget confere o SHA-256 do manifesto.</summary>
        public Task<ResultadoConsole> BaixarAsync(string id, string versao, string opcoes, string pasta, CancellationToken cancelamento) =>
            RodarAsync($"download --id {id} --version {versao} {opcoes} --skip-dependencies --download-directory \"{pasta}\" --accept-package-agreements" + Comuns,
                TimeoutDownload, cancelamento);

        private Task<ResultadoConsole> RodarAsync(string argumentos, TimeSpan timeout, CancellationToken cancelamento) =>
            _console.ExecutarAsync(InstallCommandBuilder.ConstruirFerramenta(_winget, argumentos), timeout, cancelamento);

        /// <summary>"winget show --versions" lista da mais nova para a mais antiga, abaixo da linha de traços.</summary>
        public static string LerVersaoMaisNova(string saida)
        {
            var versao = Linhas(saida).SkipWhile(l => !Regex.IsMatch(l, "^-{3,}$")).Skip(1).FirstOrDefault(l => l.Length > 0);
            return VersaoPrograma.Conhecida(versao) && versao.IndexOf(' ') < 0 ? versao : null;
        }

        /// <summary>Em "winget list" a versão é a coluna logo depois do id (que pode vir cortado com "…").</summary>
        public static string LerVersaoInstalada(string saida, string id)
        {
            foreach (var linha in Linhas(saida))
            {
                var colunas = linha.Split(new[] { ' ' }, StringSplitOptions.RemoveEmptyEntries);
                var i = Array.FindIndex(colunas, c => string.Equals(c, id, StringComparison.OrdinalIgnoreCase)
                    || c.Length > 4 && c.EndsWith("…", StringComparison.Ordinal) && id.StartsWith(c.TrimEnd('…'), StringComparison.OrdinalIgnoreCase));
                if (i < 0) continue;
                // "< 1.2" e "> 1.2": o winget só sabe o intervalo; a comparação não seria confiável.
                var versao = i + 1 < colunas.Length ? colunas[i + 1] : string.Empty;
                return VersaoPrograma.Conhecida(versao) && !versao.EndsWith("…", StringComparison.Ordinal) ? versao : string.Empty;
            }
            return null;
        }

        /// <summary>Barras de progresso reescrevem a linha com \r: vale o que ficou por último.</summary>
        private static IEnumerable<string> Linhas(string saida) =>
            (saida ?? string.Empty).Replace("\r\n", "\n").Split('\n').Select(l => l.Substring(l.LastIndexOf('\r') + 1).Trim());
    }
}
