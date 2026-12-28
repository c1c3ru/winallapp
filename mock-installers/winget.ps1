# Substituto FICTICIO do winget.exe usado no modo simulacao. Nao baixa nem instala nada.
# "show" e "list" devolvem versoes inventadas; "download" cria um instalador ficticio na pasta pedida.
# Registra o comando recebido para conferir o roteamento (winget no Win 10/11, Chocolatey no Win 7).
# Compativel com o PowerShell 2.0 do Windows 7.
$pasta = Split-Path -Parent $MyInvocation.MyCommand.Path

function Valor($nome) {
    for ($i = 0; $i -lt $lista.Count - 1; $i++) { if ($lista[$i] -eq $nome) { return $lista[$i + 1] } }
}
$lista = $args
$id = Valor '--id'
$atualizado = Join-Path $pasta 'versao-simulada.txt'

if ($args[0] -eq 'show') {
    Write-Output "Found Programa [$id]"
    Write-Output 'Version'
    Write-Output '-------'
    Write-Output '2.10.0'
    Write-Output '2.9.0'
    exit 0
}
if ($args[0] -eq 'list') {
    $versao = '2.9.0'
    if (Test-Path -LiteralPath $atualizado) { $versao = '2.10.0' }
    Write-Output 'Name      Id               Version   Source'
    Write-Output '-------------------------------------------'
    Write-Output "Programa  $id  $versao  winget"
    exit 0
}

$linha = (Get-Date -Format 'yyyy-MM-dd HH:mm:ss') + ' winget ' + ($args -join ' ')
Add-Content -LiteralPath (Join-Path $pasta 'instalacoes-simuladas.log') -Value $linha

if ($args[0] -eq 'download') {
    $destino = Valor '--download-directory'
    $conteudo = "Set-Content -LiteralPath '$atualizado' -Value '2.10.0'", 'exit 0'
    Set-Content -LiteralPath (Join-Path $destino 'Programa_2.10.0_X64_machine.ps1') -Value $conteudo
    Set-Content -LiteralPath (Join-Path $destino 'Programa_2.10.0_X64_machine.yaml') -Value 'PackageVersion: 2.10.0'
}
exit 0
