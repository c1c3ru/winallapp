using System;
using System.IO;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinAllApp.Core.Models;

namespace WinAllApp.Core.Services.Atualizacao
{
    /// <summary>Versões de um programa: neste PC, na pasta de rede e a mais nova publicada, e o que dá para fazer.</summary>
    public sealed class SituacaoPrograma
    {
        /// <summary>null = não instalado; "" = instalado com versão desconhecida.</summary>
        public string Instalada { get; set; }
        /// <summary>null = sem versão registrada (ou sem arquivo: ver <see cref="ArquivoNaRede"/>).</summary>
        public string NaRede { get; set; }
        public bool ArquivoNaRede { get; set; }
        /// <summary>A mais nova publicada ou, com "wingetVersao" no config.json, a versão fixada.</summary>
        public string Publicada { get; set; }

        /// <summary>Versão que a pasta de rede receberia; null quando não há o que baixar.</summary>
        public string BaixarPara { get; set; }
        /// <summary>Versão para a qual este PC iria; null quando não há atualização para ele.</summary>
        public string AtualizarPara { get; set; }
        public string Resumo { get; set; }
    }

    /// <summary>
    /// Procura versões novas dos programas do laboratório e abastece a pasta de rede. Usa o winget (Windows 10/11).
    /// O PC segue sempre a pasta de rede quando o instalador está nela, para a sala inteira ficar na mesma versão.
    /// </summary>
    public sealed class AtualizadorProgramas
    {
        private readonly ContextoInstalacao _contexto;
        private readonly ClienteWinget _winget;

        public AtualizadorProgramas(ContextoInstalacao contexto, IExecutorConsole console)
        {
            _contexto = contexto ?? throw new ArgumentNullException(nameof(contexto));
            _winget = new ClienteWinget(console, contexto.Ambiente.CaminhoWinget);
        }

        /// <summary>null quando esta máquina consegue procurar atualizações; senão, a explicação para o técnico.</summary>
        public string MotivoIndisponivel
        {
            get
            {
                var ambiente = _contexto.Ambiente;
                if (!ambiente.UsaWinget)
                    return $"O {ambiente.NomeWindows} não tem winget, então daqui não dá para procurar versões novas. " +
                           "Use um PC com Windows 10 ou 11 para atualizar a pasta de rede e, neste, instale normalmente pela tela principal.";
                return ambiente.WingetDisponivel ? null
                    : "O winget não foi encontrado neste Windows. Instale o \"Instalador de Aplicativo\" da Microsoft Store e abra de novo.";
            }
        }

        /// <summary>Por que este programa não é verificado automaticamente; null quando é.</summary>
        public static string MotivoManual(Programa programa)
        {
            switch (CategoriaResolver.Resolver(programa))
            {
                case CategoriaInstalacao.OfflineLicenciado: return "Licenciado: atualize pelo site do fabricante.";
                case CategoriaInstalacao.CopiaPasta: return "Cópia de pasta: atualize os arquivos na pasta de rede.";
                case CategoriaInstalacao.OfflineGratuito: return "Sem pacote no winget: atualização manual na pasta de rede.";
                default: return string.IsNullOrWhiteSpace(programa.WingetId) ? "Sem pacote no winget: atualização manual na pasta de rede." : null;
            }
        }

        /// <summary>Só consulta; não altera nada no PC nem na rede.</summary>
        public async Task<SituacaoPrograma> AnalisarAsync(Programa programa, CancellationToken cancelamento)
        {
            var id = programa.WingetId.Trim();
            var fixada = string.IsNullOrWhiteSpace(programa.WingetVersao) ? null : programa.WingetVersao.Trim();
            var s = new SituacaoPrograma
            {
                Publicada = fixada ?? await _winget.VersaoMaisNovaAsync(id, cancelamento).ConfigureAwait(false),
                Instalada = await _winget.VersaoInstaladaAsync(id, cancelamento).ConfigureAwait(false)
            };

            var caminho = CaminhoNaRede(programa);
            s.ArquivoNaRede = caminho != null && _contexto.ArquivoExiste(caminho);
            if (s.ArquivoNaRede) s.NaRede = PastaDeRede.LerVersao(caminho);

            if (s.Publicada == null)
            {
                s.Resumo = "Não encontrado no winget: verifique no site do fabricante.";
                return s;
            }

            // Um arquivo sem registro num programa de versão fixa foi posto ali de propósito: não se troca.
            var redeDesatualizada = !s.ArquivoNaRede || (s.NaRede == null ? fixada == null : VersaoPrograma.EhMaisNova(s.Publicada, s.NaRede));
            if (redeDesatualizada && caminho != null && !string.IsNullOrWhiteSpace(programa.WingetDownload)) s.BaixarPara = s.Publicada;

            var origemDoPc = s.ArquivoNaRede ? s.NaRede : s.Publicada;
            if (VersaoPrograma.EhMaisNova(origemDoPc, s.Instalada) && _contexto.Ambiente.Atende(programa.WindowsMinimo)) s.AtualizarPara = origemDoPc;

            s.Resumo = Resumir(s, redeDesatualizada, fixada != null);
            return s;
        }

        private static string Resumir(SituacaoPrograma s, bool redeDesatualizada, bool fixada)
        {
            var partes = new System.Collections.Generic.List<string>();
            if (s.AtualizarPara != null) partes.Add($"Este PC pode ir para a {s.AtualizarPara}.");
            if (s.BaixarPara != null)
                partes.Add(!s.ArquivoNaRede ? "Falta na pasta de rede."
                    : s.NaRede == null ? "A versão que está na rede não tem registro." : "Há versão nova para a pasta de rede.");
            else if (redeDesatualizada && s.ArquivoNaRede)
                partes.Add("O instalador da rede precisa ser conferido e trocado à mão.");
            if (partes.Count == 0) partes.Add(fixada ? "Versão fixada no config.json." : "Em dia.");
            return string.Join(" ", partes);
        }

        /// <summary>
        /// Baixa com o winget para uma pasta temporária deste PC e publica na pasta de rede com o nome do config.json.
        /// Devolve o texto do resultado; falha vira exceção e o instalador antigo continua no lugar.
        /// </summary>
        public async Task<string> BaixarParaRedeAsync(Programa programa, string versao, CancellationToken cancelamento)
        {
            var destino = CaminhoNaRede(programa) ?? throw new InvalidOperationException("Programa sem \"instalador\" no config.json.");
            var temporaria = Path.Combine(Path.GetTempPath(), "WinAllApp-download-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(temporaria);
            try
            {
                var r = await _winget.BaixarAsync(programa.WingetId.Trim(), versao, programa.WingetDownload.Trim(), temporaria, cancelamento).ConfigureAwait(false);
                if (r.Codigo != 0)
                    throw new InvalidOperationException($"O winget não conseguiu baixar a {versao} (código 0x{r.Codigo:X8}). O instalador da rede não mudou.");

                var extensao = Path.GetExtension(destino);
                var baixados = Directory.GetFiles(temporaria, "*", SearchOption.AllDirectories)
                    .Where(f => string.Equals(Path.GetExtension(f), extensao, StringComparison.OrdinalIgnoreCase)).ToList();
                if (baixados.Count != 1)
                    throw new InvalidOperationException($"O download não trouxe um único arquivo {extensao}, como o config.json espera. O instalador da rede não mudou.");

                cancelamento.ThrowIfCancellationRequested();
                var guardado = PastaDeRede.Publicar(baixados[0], destino, versao);
                return $"{versao} gravada na pasta de rede." + (guardado == null ? string.Empty : " A anterior está em " + guardado);
            }
            finally
            {
                try { Directory.Delete(temporaria, recursive: true); }
                catch (IOException) { }
                catch (UnauthorizedAccessException) { }
            }
        }

        /// <summary>null quando o programa não tem instalador no config ou a pasta de rede não foi informada.</summary>
        private string CaminhoNaRede(Programa programa) =>
            string.IsNullOrWhiteSpace(programa.Instalador) || string.IsNullOrWhiteSpace(_contexto.PastaInstaladores)
                ? null
                : InstallCommandBuilder.ResolverCaminho(programa, _contexto.PastaInstaladores);
    }
}
