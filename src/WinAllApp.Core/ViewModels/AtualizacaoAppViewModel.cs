using System;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using WinAllApp.Core.Services.Atualizacao;

namespace WinAllApp.Core.ViewModels
{
    /// <summary>
    /// Faixa "Nova versão disponível" da tela principal. A verificação roda uma vez ao abrir, em segundo plano;
    /// sem internet o app segue normal (só uma linha no registro). Nada é trocado sem o clique do técnico.
    /// </summary>
    public sealed class AtualizacaoAppViewModel : ObservableObject
    {
        private readonly AtualizadorApp _atualizador;
        private readonly string _executavel;
        private readonly Func<bool> _ocupado;
        private readonly Action _reiniciar;
        private readonly Action<string> _registrar;
        private ManifestoVersao _nova;
        private bool _visivel;
        private bool _atualizando;
        private string _texto;

        /// <param name="ocupado">Há instalação ou outra janela em andamento? Se sim, a troca é feita mas o app não reinicia.</param>
        /// <param name="reiniciar">Abre o .exe novo e encerra este.</param>
        public AtualizacaoAppViewModel(AtualizadorApp atualizador, string executavel, Func<bool> ocupado, Action reiniciar, Action<string> registrar)
        {
            _atualizador = atualizador ?? throw new ArgumentNullException(nameof(atualizador));
            _executavel = executavel;
            _ocupado = ocupado ?? (() => false);
            _reiniciar = reiniciar ?? (() => { });
            _registrar = registrar ?? (_ => { });
            AtualizarCommand = new AsyncRelayCommand(AtualizarAsync, () => _nova != null && !Atualizando);
            DepoisCommand = new RelayCommand(() => Visivel = false, () => !Atualizando);
        }

        public AsyncRelayCommand AtualizarCommand { get; }
        public RelayCommand DepoisCommand { get; }

        public bool Visivel
        {
            get => _visivel;
            private set => Set(ref _visivel, value);
        }

        public bool Atualizando
        {
            get => _atualizando;
            private set
            {
                if (!Set(ref _atualizando, value)) return;
                AtualizarCommand.NotificarMudanca();
                DepoisCommand.NotificarMudanca();
            }
        }

        public string Texto
        {
            get => _texto;
            private set => Set(ref _texto, value);
        }

        public async Task VerificarAsync()
        {
            try
            {
                _nova = await _atualizador.VerificarAsync(CancellationToken.None);
            }
            catch (Exception ex)
            {
                _registrar("Atualização do app: não foi possível verificar (" + ex.Message + ").");
                return;
            }

            if (_nova == null)
            {
                _registrar("Atualização do app: nenhuma versão estável mais nova que a " + _atualizador.VersaoAtual + ".");
                return;
            }

            Texto = $"Nova versão {_nova.Versao} disponível (você usa a {_atualizador.VersaoAtual}).";
            Visivel = true;
            AtualizarCommand.NotificarMudanca();
            _registrar("Atualização do app: " + Texto);
        }

        private async Task AtualizarAsync()
        {
            var nova = _nova;
            if (_ocupado())
            {
                Texto = $"Termine o que está em andamento e clique de novo para atualizar para a {nova.Versao}.";
                return;
            }

            Atualizando = true;
            Texto = $"Baixando e conferindo a versão {nova.Versao}…";
            try
            {
                // Task.Run: o .exe pode estar numa pasta de rede lenta.
                await Task.Run(() => _atualizador.AplicarAsync(nova, _executavel, CancellationToken.None));
            }
            catch (Exception ex)
            {
                var motivo = ex is UnauthorizedAccessException || ex is IOException
                    ? "sem permissão para trocar o arquivo ou ele está em uso: " + ex.Message
                    : ex.Message;
                Texto = $"Não foi possível atualizar: {motivo} Você pode baixar em {AtualizadorApp.PaginaReleases}.";
                _registrar("ERRO: " + Texto);
                Atualizando = false;
                return;
            }

            _nova = null;
            Atualizando = false;
            _registrar($"Atualização do app: versão {nova.Versao} instalada.");
            Texto = $"Versão {nova.Versao} instalada. Ela será usada na próxima vez que o app for aberto.";
            if (_ocupado()) return; // uma instalação começou durante o download: não se encerra o app no meio dela
            try
            {
                _reiniciar();
            }
            catch (Exception ex)
            {
                _registrar("Não foi possível reabrir o app sozinho: " + ex.Message);
            }
        }
    }
}
