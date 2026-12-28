using System;
using System.Collections.Concurrent;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using WinAllApp.Core.Models;
using WinAllApp.Core.Services;
using WinAllApp.Core.Services.Atualizacao;
using WinAllApp.Core.ViewModels;
using Xunit;

namespace WinAllApp.Core.Tests
{
    /// <summary>Versões novas dos programas: consultar o winget, abastecer a pasta de rede e atualizar o PC, sempre com confirmação.</summary>
    public class AtualizacaoProgramasTests
    {
        /// <summary>winget de mentira, com a saída no formato do verdadeiro.</summary>
        private sealed class WingetFalso : IExecutorConsole, IProcessRunner
        {
            public string Publicada = "2.10.0";
            public string Instalada = "2.9.0";
            public string InstaladaDepois = "2.10.0";
            public string[] ArquivosBaixados = { "Prog_2.10.0_X64.exe", "Prog_2.10.0_X64.yaml" };
            public int CodigoDownload;
            public ConcurrentQueue<string> Comandos { get; } = new ConcurrentQueue<string>();
            public ConcurrentQueue<InstallCommand> Instalacoes { get; } = new ConcurrentQueue<InstallCommand>();

            public Task<ResultadoConsole> ExecutarAsync(InstallCommand comando, TimeSpan timeout, CancellationToken cancelamento)
            {
                var args = comando.Argumentos;
                Comandos.Enqueue(args);
                if (args.StartsWith("show ")) return Resposta(Publicada == null ? -1978335212 : 0, $"Encontrado Prog [Ed.Prog]\r\nVersão\r\n-------\r\n{Publicada}\r\n2.0\r\n");
                if (args.StartsWith("list "))
                    return Resposta(Instalada == null ? -1978335212 : 0,
                        $"Nome  ID       Versão  Disponível  Origem\r\n-----------------\r\nProg  Ed.Prog  {Instalada}  9.9  winget\r\n");
                var pasta = Regex.Match(args, "--download-directory \"([^\"]+)\"").Groups[1].Value;
                if (CodigoDownload == 0) foreach (var a in ArquivosBaixados) File.WriteAllText(Path.Combine(pasta, a), "novo");
                return Resposta(CodigoDownload, "");
            }

            Task<int> IProcessRunner.ExecutarAsync(InstallCommand comando, TimeSpan timeout, CancellationToken cancelamento)
            {
                Instalacoes.Enqueue(comando);
                Instalada = InstaladaDepois;
                return Task.FromResult(0);
            }

            private static Task<ResultadoConsole> Resposta(int codigo, string saida) => Task.FromResult(new ResultadoConsole(codigo, saida));
        }

        private readonly string _rede = Dados.NovaPastaTemporaria();
        private readonly WingetFalso _winget = new WingetFalso();
        private readonly Programa _programa = new Programa
        {
            Id = "prog", Nome = "Prog", Categoria = "gerenciador", WingetId = "Ed.Prog", WingetDownload = "--installer-type nullsoft",
            Instalador = Path.Combine("Prog", "setup.exe"), Argumentos = "/S"
        };

        private string Instalador => Path.Combine(_rede, "Prog", "setup.exe");

        private void PorNaRede(string versao)
        {
            var origem = Path.Combine(Dados.NovaPastaTemporaria(), "x.exe");
            File.WriteAllText(origem, "conteudo " + versao);
            if (versao != null) PastaDeRede.Publicar(origem, Instalador, versao);
            else
            {
                Directory.CreateDirectory(Path.GetDirectoryName(Instalador));
                File.Copy(origem, Instalador);
            }
        }

        private ContextoInstalacao Contexto(AmbienteSistema ambiente = null) =>
            new ContextoInstalacao(_rede, null, ambiente ?? new AmbienteSistema { CaminhoWinget = Path.Combine(_rede, "winget.exe") });

        private Task<SituacaoPrograma> Analisar() => new AtualizadorProgramas(Contexto(), _winget).AnalisarAsync(_programa, default);

        private AtualizarProgramasViewModel CriarTela(AmbienteSistema ambiente = null, params Programa[] outros)
        {
            SynchronizationContext.SetSynchronizationContext(null);
            var contexto = Contexto(ambiente);
            var fila = new InstallQueue(_winget, new CopiadorPastas(), new RoteadorInstalacao(contexto));
            return new AtualizarProgramasViewModel("LCC", outros.Concat(new[] { _programa }), new AtualizadorProgramas(contexto, _winget), fila);
        }

        // ===== Leitura da saída do winget =====

        [Theory]
        [InlineData("Found GeoGebra Classic [GeoGebra.Classic]\r\nVersion\r\n----------\r\n6.0.940\r\n6.0.900\r\n", "6.0.940")]
        [InlineData("\r   - \r   \\ \rEncontrado X [A.B]\r\nVersão\r\n-------\r\n3.5.29+4.12\r\n", "3.5.29+4.12")]
        [InlineData("Nenhum pacote encontrado que corresponda aos critérios de entrada.\r\n", null)]
        public void VersaoMaisNova_NaoDependeDoIdioma(string saida, string esperada) => Assert.Equal(esperada, ClienteWinget.LerVersaoMaisNova(saida));

        [Theory]
        [InlineData("GeoGebra Classic  GeoGebra.Classic  6.0.900  6.0.940  winget", "6.0.900")]
        [InlineData("GeoGebra Clássico GeoGebra.Clas…    6.0.900  winget", "6.0.900")]
        [InlineData("GeoGebra Classic  GeoGebra.Classic  Unknown  6.0.940  winget", "")]
        [InlineData("GeoGebra Classic  GeoGebra.Classic  < 6.0.940  winget", "")]
        [InlineData("GeoGebra Classic  GeoGebra.Classic.5  5.2  winget", null)]
        public void VersaoInstalada_VemDaColunaDepoisDoId(string linha, string esperada) =>
            Assert.Equal(esperada, ClienteWinget.LerVersaoInstalada("Nome  ID  Versão\r\n------\r\n" + linha + "\r\n", "GeoGebra.Classic"));

        // ===== O que oferecer =====

        [Theory]
        // instalada, na rede ("-" sem arquivo, "?" sem registro), publicada → baixar para a rede, atualizar o PC
        [InlineData("2.9.0", "2.9.0", "2.10.0", "2.10.0", null)] // o PC espera a rede: a sala fica toda igual
        [InlineData("2.9.0", "2.10.0", "2.10.0", null, "2.10.0")]
        [InlineData("2.8.0", "2.9.0", "2.10.0", "2.10.0", "2.9.0")]
        [InlineData("2.9.0", "-", "2.10.0", "2.10.0", "2.10.0")]
        [InlineData("2.9.0", "?", "2.10.0", "2.10.0", null)]
        [InlineData("2.10.0", "2.10.0", "2.10.0", null, null)]
        [InlineData("3.0", "2.10.0", "2.10.0", null, null)] // nunca rebaixa
        [InlineData(null, "2.10.0", "2.10.0", null, null)] // não instalado: é instalação, não atualização
        [InlineData("Unknown", "2.10.0", "2.10.0", null, null)]
        [InlineData("2.9.0", "2.9.0", null, null, null)]
        public async Task Analise_DecideOQueOferecer(string instalada, string rede, string publicada, string baixar, string atualizar)
        {
            _winget.Instalada = instalada;
            _winget.Publicada = publicada;
            if (rede != "-") PorNaRede(rede == "?" ? null : rede);

            var s = await Analisar();

            Assert.Equal(baixar, s.BaixarPara);
            Assert.Equal(atualizar, s.AtualizarPara);
        }

        [Fact]
        public async Task VersaoFixadaNoConfig_NaoViraAMaisNova()
        {
            _programa.WingetVersao = "2.0";
            _winget.Instalada = "2.0";
            PorNaRede(null); // posto à mão pela TI

            var s = await Analisar();

            Assert.Equal("2.0", s.Publicada);
            Assert.Null(s.BaixarPara);
            Assert.Null(s.AtualizarPara);
        }

        [Fact]
        public async Task SemOpcoesDeDownload_AvisaMasNaoOfereceTrocarOArquivo()
        {
            _programa.WingetDownload = null;
            PorNaRede("2.9.0");
            var s = await Analisar();
            Assert.Null(s.BaixarPara);
            Assert.Contains("à mão", s.Resumo);
        }

        [Fact]
        public async Task InstaladorTrocadoAMaoNaRede_PerdeORegistroDeVersao()
        {
            PorNaRede("2.10.0");
            File.WriteAllText(Instalador, "outro arquivo, de outro tamanho, copiado pela TI");
            Assert.Null((await Analisar()).NaRede);
        }

        // ===== Pasta de rede =====

        [Fact]
        public async Task Baixar_TrocaOInstaladorEGuardaOAnterior()
        {
            PorNaRede("2.9.0");
            await new AtualizadorProgramas(Contexto(), _winget).BaixarParaRedeAsync(_programa, "2.10.0", default);

            Assert.Equal("novo", File.ReadAllText(Instalador));
            Assert.Equal("2.10.0", PastaDeRede.LerVersao(Instalador));
            var guardado = Assert.Single(Directory.GetFiles(Path.Combine(_rede, "Prog", "_anteriores")));
            Assert.StartsWith("setup-2.9.0-", Path.GetFileName(guardado));
            Assert.Equal("conteudo 2.9.0", File.ReadAllText(guardado));

            var comando = _winget.Comandos.Single();
            Assert.Contains("download --id Ed.Prog --version 2.10.0 --installer-type nullsoft ", comando);
            Assert.DoesNotContain("--ignore-security-hash", comando);
            Assert.False(Directory.Exists(Regex.Match(comando, "--download-directory \"([^\"]+)\"").Groups[1].Value)); // temporária apagada
        }

        [Theory]
        [InlineData(1, "Prog.exe")] // o winget falhou (ex.: hash não confere)
        [InlineData(0, "Prog.zip")] // outro tipo de pacote
        [InlineData(0, "A.exe|B.exe")]
        public async Task Baixar_ComProblema_MantemOInstaladorAtual(int codigo, string arquivos)
        {
            PorNaRede("2.9.0");
            _winget.CodigoDownload = codigo;
            _winget.ArquivosBaixados = arquivos.Split('|');

            await Assert.ThrowsAsync<InvalidOperationException>(() =>
                new AtualizadorProgramas(Contexto(), _winget).BaixarParaRedeAsync(_programa, "2.10.0", default));

            Assert.Equal("conteudo 2.9.0", File.ReadAllText(Instalador));
            Assert.Equal("2.9.0", PastaDeRede.LerVersao(Instalador));
        }

        // ===== Tela =====

        [Fact]
        public async Task Tela_NadaVemMarcadoENadaMudaSemConfirmacao()
        {
            PorNaRede("2.9.0");
            var tela = CriarTela();
            await tela.VerificarAsync();

            var item = tela.Programas.Single();
            Assert.False(item.Selecionado);
            Assert.False(tela.BaixarCommand.CanExecute(null));

            item.Selecionado = true;
            string pergunta = null;
            tela.Confirmar = p => { pergunta = p; return false; };
            tela.BaixarCommand.Execute(null);
            await tela.BaixarCommand.Execucao;

            Assert.Contains("Prog: 2.9.0 → 2.10.0", pergunta);
            Assert.Contains("Windows 7", pergunta);
            Assert.Equal("conteudo 2.9.0", File.ReadAllText(Instalador));
            Assert.DoesNotContain(_winget.Comandos, c => c.StartsWith("download"));
        }

        [Fact]
        public async Task Tela_BaixaParaARedeEDepoisAtualizaOPcPeloInstaladorDaRede()
        {
            PorNaRede("2.9.0");
            var tela = CriarTela();
            tela.Confirmar = _ => true;
            await tela.VerificarAsync();
            var item = tela.Programas.Single();
            item.Selecionado = true;
            Assert.False(tela.AtualizarCommand.CanExecute(null)); // a rede ainda tem a versão do PC

            tela.BaixarCommand.Execute(null);
            await tela.BaixarCommand.Execucao;
            Assert.Equal("2.10.0", item.NaRedeTexto);
            Assert.True(tela.AtualizarCommand.CanExecute(null));

            tela.AtualizarCommand.Execute(null);
            await tela.AtualizarCommand.Execucao;
            var comando = Assert.Single(_winget.Instalacoes);
            Assert.Equal(Instalador, comando.Arquivo);
            Assert.Equal("/S", comando.Argumentos);
            Assert.Equal("2.10.0", item.InstaladaTexto);
            Assert.False(item.PodeSelecionar);
            Assert.StartsWith("1 de 1 atualizado", tela.Status);
        }

        [Fact]
        public async Task Tela_InstaladorSemErroMasVersaoIgual_ApareceComoFalha()
        {
            PorNaRede("2.10.0");
            _winget.InstaladaDepois = "2.9.0";
            var tela = CriarTela();
            tela.Confirmar = _ => true;
            await tela.VerificarAsync();
            tela.Programas.Single().Selecionado = true;
            tela.AtualizarCommand.Execute(null);
            await tela.AtualizarCommand.Execucao;

            Assert.True(tela.Programas.Single().Falhou);
            Assert.Contains("0 de 1", tela.Status);
        }

        [Fact]
        public void Tela_NoWindows7_ExplicaENaoDeixaVerificar()
        {
            var tela = CriarTela(new AmbienteSistema { VersaoWindows = AmbienteSistema.Windows7, BuildWindows = 7601 });
            Assert.False(tela.VerificarCommand.CanExecute(null));
            Assert.Contains("Windows 7", tela.Status);
        }

        [Fact]
        public async Task Tela_LicenciadosFicamManuaisESemConsulta()
        {
            var licenciado = new Programa { Id = "cad", Nome = "CAD", Categoria = "offline_licenciado", Instalador = "cad.exe", WingetId = "Ed.Cad" };
            var tela = CriarTela(null, licenciado);
            await tela.VerificarAsync();

            Assert.Contains("fabricante", tela.Programas.Last().Resumo);
            Assert.False(tela.Programas.Last().PodeSelecionar);
            Assert.DoesNotContain(_winget.Comandos, c => c.Contains("Ed.Cad"));
        }

        /// <summary>
        /// Só pode ser trocado sozinho o instalador que o winget entrega no mesmo formato e que tem parâmetro silencioso
        /// no config; senão a próxima instalação em lote ficaria presa numa janela.
        /// </summary>
        [Fact]
        public void ConfigReal_DownloadAutomaticoSoParaInstaladorSilenciosoEGratuito()
        {
            var config = ConfigLoader.CarregarArquivo(Path.Combine(Dados.Pasta, "app", "config.json")).Config;
            var automaticos = config.Programas.Where(p => p.WingetDownload != null).ToList();
            Assert.Equal(11, automaticos.Count);
            foreach (var p in automaticos)
            {
                Assert.Equal(CategoriaInstalacao.Gerenciador, CategoriaResolver.Resolver(p));
                Assert.False(string.IsNullOrWhiteSpace(p.WingetId), p.Id);
                Assert.False(string.IsNullOrWhiteSpace(p.Argumentos), p.Id);
                var msi = p.WingetDownload.Contains("wix") || p.WingetDownload.Contains("--installer-type msi");
                Assert.Equal(msi ? ".msi" : ".exe", Path.GetExtension(p.Instalador.Replace('\\', '/')));
            }
        }
    }
}
