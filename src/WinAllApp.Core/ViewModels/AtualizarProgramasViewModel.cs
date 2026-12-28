using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.Linq;
using System.Threading;
using System.Threading.Tasks;
using WinAllApp.Core.Models;
using WinAllApp.Core.Services;
using WinAllApp.Core.Services.Atualizacao;

namespace WinAllApp.Core.ViewModels
{
    /// <summary>Uma linha da tela "Atualizar programas".</summary>
    public sealed class ProgramaAtualizavelViewModel : ObservableObject
    {
        private SituacaoPrograma _situacao;
        private bool _selecionado;
        private bool _trabalhando;
        private bool _falhou;
        private string _resumo;

        public ProgramaAtualizavelViewModel(Programa programa)
        {
            Programa = programa ?? throw new ArgumentNullException(nameof(programa));
            MotivoManual = AtualizadorProgramas.MotivoManual(programa);
            _resumo = MotivoManual ?? "Ainda não verificado.";
        }

        public Programa Programa { get; }
        public string Nome => Programa.Nome ?? Programa.Id;
        public string MotivoManual { get; }

        public event EventHandler SelecaoAlterada;

        public SituacaoPrograma Situacao
        {
            get => _situacao;
            set
            {
                if (!Set(ref _situacao, value)) return;
                OnPropertyChanged(nameof(InstaladaTexto));
                OnPropertyChanged(nameof(NaRedeTexto));
                OnPropertyChanged(nameof(PublicadaTexto));
                OnPropertyChanged(nameof(PodeSelecionar));
                if (!PodeSelecionar) Selecionado = false;
            }
        }

        public string InstaladaTexto => Situacao == null ? "–" : Situacao.Instalada == null ? "não instalado"
            : Situacao.Instalada.Length == 0 ? "desconhecida" : Situacao.Instalada;
        public string NaRedeTexto => Situacao == null ? "–" : !Situacao.ArquivoNaRede ? "não está lá" : Situacao.NaRede ?? "sem registro";
        public string PublicadaTexto => Situacao?.Publicada ?? "–";

        public bool PodeSelecionar => Situacao != null && (Situacao.BaixarPara != null || Situacao.AtualizarPara != null);

        /// <summary>Começa sempre desmarcado: nenhuma atualização é feita sem o técnico escolher.</summary>
        public bool Selecionado
        {
            get => _selecionado;
            set
            {
                if (Set(ref _selecionado, value && PodeSelecionar)) SelecaoAlterada?.Invoke(this, EventArgs.Empty);
                else OnPropertyChanged();
            }
        }

        public bool Trabalhando
        {
            get => _trabalhando;
            set => Set(ref _trabalhando, value);
        }

        public bool Falhou
        {
            get => _falhou;
            set => Set(ref _falhou, value);
        }

        public string Resumo
        {
            get => _resumo;
            set => Set(ref _resumo, value);
        }
    }

    /// <summary>
    /// Tela "Atualizar programas": compara a versão deste PC, a da pasta de rede e a publicada, e só age no que o técnico
    /// marcar e confirmar. Baixar para a rede e atualizar o PC são botões separados.
    /// </summary>
    public sealed class AtualizarProgramasViewModel : ObservableObject
    {
        private readonly AtualizadorProgramas _atualizador;
        private readonly InstallQueue _fila;
        private readonly Action<string> _registrar;
        private CancellationTokenSource _cancelamento;
        private bool _ocupado;
        private string _status;

        public AtualizarProgramasViewModel(string titulo, IEnumerable<Programa> programas, AtualizadorProgramas atualizador, InstallQueue fila,
            Action<string> registrar = null)
        {
            _atualizador = atualizador ?? throw new ArgumentNullException(nameof(atualizador));
            _fila = fila ?? throw new ArgumentNullException(nameof(fila));
            _registrar = registrar ?? (_ => { });
            Titulo = titulo;
            // Os que dá para verificar primeiro; os manuais no fim, com o motivo.
            Programas = new ObservableCollection<ProgramaAtualizavelViewModel>(
                programas.Select(p => new ProgramaAtualizavelViewModel(p)).OrderBy(p => p.MotivoManual != null));
            foreach (var p in Programas) p.SelecaoAlterada += (s, e) => NotificarComandos();

            VerificarCommand = new AsyncRelayCommand(VerificarAsync, () => !Ocupado && _atualizador.MotivoIndisponivel == null);
            BaixarCommand = new AsyncRelayCommand(BaixarAsync, () => !Ocupado && ParaBaixar.Any());
            AtualizarCommand = new AsyncRelayCommand(AtualizarAsync, () => !Ocupado && ParaAtualizar.Any());
            CancelarCommand = new RelayCommand(Cancelar, () => Ocupado && _cancelamento?.IsCancellationRequested == false);
            Status = _atualizador.MotivoIndisponivel ?? string.Empty;
        }

        public string Titulo { get; }
        public ObservableCollection<ProgramaAtualizavelViewModel> Programas { get; }
        public AsyncRelayCommand VerificarCommand { get; }
        public AsyncRelayCommand BaixarCommand { get; }
        public AsyncRelayCommand AtualizarCommand { get; }
        public RelayCommand CancelarCommand { get; }

        /// <summary>Pergunta sim/não ao técnico. Sem ela definida, nada é alterado.</summary>
        public Func<string, bool> Confirmar { get; set; }

        private IEnumerable<ProgramaAtualizavelViewModel> ParaBaixar => Programas.Where(p => p.Selecionado && p.Situacao.BaixarPara != null);
        private IEnumerable<ProgramaAtualizavelViewModel> ParaAtualizar => Programas.Where(p => p.Selecionado && p.Situacao.AtualizarPara != null);

        public string TextoBaixar => $"Baixar para a pasta de rede ({ParaBaixar.Count()})";
        public string TextoAtualizar => $"Atualizar neste PC ({ParaAtualizar.Count()})";

        public bool Ocupado
        {
            get => _ocupado;
            private set
            {
                if (!Set(ref _ocupado, value)) return;
                OnPropertyChanged(nameof(Livre));
                NotificarComandos();
            }
        }

        public bool Livre => !Ocupado;

        public string Status
        {
            get => _status;
            private set => Set(ref _status, value);
        }

        /// <summary>Consulta as versões, um programa de cada vez. Não altera nada.</summary>
        public Task VerificarAsync() => RodarAsync("Verificação", Programas.Where(p => p.MotivoManual == null).ToList(), "Verificando",
            VerificarItemAsync, _ =>
            {
                var novas = Programas.Count(p => p.PodeSelecionar);
                return novas == 0 ? "Nenhuma atualização disponível para aplicar por aqui."
                    : $"{novas} programa(s) com atualização. Marque os que quiser e escolha o que fazer.";
            });

        private async Task VerificarItemAsync(ProgramaAtualizavelViewModel item, CancellationToken cancelamento)
        {
            item.Situacao = await Task.Run(() => _atualizador.AnalisarAsync(item.Programa, cancelamento));
            item.Resumo = item.Situacao.Resumo;
        }

        private async Task BaixarAsync()
        {
            var itens = ParaBaixar.ToList();
            var pergunta = "Baixar para a pasta de rede?\n\n"
                           + string.Join("\n", itens.Select(i => $"• {i.Nome}: {i.NaRedeTexto} → {i.Situacao.BaixarPara}"))
                           + "\n\nTodos os laboratórios que usam esses programas passarão a instalar a versão nova. "
                           + "Se ainda houver PCs com Windows 7, confirme antes que ela funciona neles. "
                           + "O instalador atual fica guardado na subpasta _anteriores.";
            if (Confirmar?.Invoke(pergunta) != true) return;

            await RodarAsync("Download para a rede", itens, "Baixando", async (item, cancelamento) =>
            {
                var texto = await Task.Run(() => _atualizador.BaixarParaRedeAsync(item.Programa, item.Situacao.BaixarPara, cancelamento));
                await VerificarItemAsync(item, cancelamento);
                item.Resumo = texto + " " + item.Situacao.Resumo;
            }, feitos => $"{feitos} de {itens.Count} baixado(s) para a pasta de rede.");
        }

        private async Task AtualizarAsync()
        {
            var itens = ParaAtualizar.ToList();
            var pergunta = "Atualizar neste PC?\n\n"
                           + string.Join("\n", itens.Select(i => $"• {i.Nome}: {i.InstaladaTexto} → {i.Situacao.AtualizarPara}"))
                           + "\n\nFeche esses programas antes de continuar. Os outros PCs do laboratório não são alterados.";
            if (Confirmar?.Invoke(pergunta) != true) return;

            await RodarAsync("Atualização deste PC", itens, "Atualizando", async (item, cancelamento) =>
            {
                // A mesma fila da tela principal: instalador da rede, se houver; senão, winget.
                var resultado = (await Task.Run(() => _fila.ExecutarAsync(new[] { item.Programa }, null, cancelamento))).Single();
                if (resultado.Estado == EstadoInstalacao.Cancelado) throw new OperationCanceledException();
                if (!resultado.Sucesso) throw new InvalidOperationException(resultado.Mensagem);

                var alvo = item.Situacao.AtualizarPara;
                await VerificarItemAsync(item, cancelamento);
                // O instalador disse que deu certo; confere se a versão mudou mesmo.
                if (item.Situacao.AtualizarPara != null && resultado.Estado != EstadoInstalacao.SucessoReiniciar)
                    throw new InvalidOperationException($"O instalador terminou sem erro, mas o Windows ainda mostra a versão {item.InstaladaTexto} (esperada: {alvo}).");
                item.Resumo = resultado.Mensagem + " " + item.Resumo;
            }, feitos => $"{feitos} de {itens.Count} atualizado(s) neste PC.");
        }

        /// <summary>Roda a ação item por item. A falha de um aparece na linha dele e não interrompe os outros.</summary>
        private async Task RodarAsync(string operacao, IReadOnlyList<ProgramaAtualizavelViewModel> itens, string verbo,
            Func<ProgramaAtualizavelViewModel, CancellationToken, Task> acao, Func<int, string> resumo)
        {
            if (Ocupado) return;
            _cancelamento = new CancellationTokenSource();
            Ocupado = true;
            var feitos = 0;
            var falhas = 0;
            try
            {
                for (var i = 0; i < itens.Count; i++)
                {
                    var item = itens[i];
                    _cancelamento.Token.ThrowIfCancellationRequested();
                    Status = $"{verbo} {item.Nome} ({i + 1} de {itens.Count})…";
                    item.Trabalhando = true;
                    item.Falhou = false;
                    try
                    {
                        await acao(item, _cancelamento.Token);
                        feitos++;
                    }
                    catch (OperationCanceledException)
                    {
                        item.Resumo = "Cancelado.";
                        throw;
                    }
                    catch (Exception ex)
                    {
                        falhas++;
                        item.Falhou = true;
                        item.Resumo = "Falhou: " + ex.Message;
                    }
                    finally
                    {
                        item.Trabalhando = false;
                    }
                    if (item.Falhou || operacao != "Verificação") _registrar($"{operacao}: {item.Nome}: {item.Resumo}");
                }
                Status = resumo(feitos) + (falhas > 0 ? $" {falhas} com falha: veja o motivo na linha." : string.Empty);
            }
            catch (OperationCanceledException)
            {
                Status = operacao + " cancelada.";
            }
            finally
            {
                _cancelamento.Dispose();
                _cancelamento = null;
                Ocupado = false;
            }
            _registrar($"{operacao}: {Status}");
        }

        public void Cancelar()
        {
            if (_cancelamento == null || _cancelamento.IsCancellationRequested) return;
            _cancelamento.Cancel();
            Status = "Cancelando…";
            NotificarComandos();
        }

        private void NotificarComandos()
        {
            OnPropertyChanged(nameof(TextoBaixar));
            OnPropertyChanged(nameof(TextoAtualizar));
            VerificarCommand.NotificarMudanca();
            BaixarCommand.NotificarMudanca();
            AtualizarCommand.NotificarMudanca();
            CancelarCommand.NotificarMudanca();
        }
    }
}
