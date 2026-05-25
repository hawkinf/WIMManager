# WIM/ESD Manager

Interface gráfica Windows para gerenciar imagens WIM/ESD usando o **DISM** (Deployment Image Servicing and Management).

## Pré-requisitos

| Requisito | Motivo |
|-----------|--------|
| Windows 10 ou 11 (64-bit) | WPF e DISM |
| [.NET 8 SDK](https://dotnet.microsoft.com/download/dotnet/8.0) | Compilar e executar o projeto |
| DISM | Já incluído no Windows; usado pelo aplicativo |
| Privilégios de **Administrador** | Necessário para o DISM e definido em `app.manifest` |

Na primeira execução, se o DISM não estiver acessível, o programa exibe um aviso pedindo para executar como Administrador.

## Compilar e executar

Abra o **PowerShell ou CMD como Administrador** na pasta do repositório.

### Opção 1: script automatizado

```powershell
.\build.ps1
```

Para apenas compilar, sem iniciar a interface:

```powershell
.\build.ps1 -BuildOnly
```

Para publicar um executável em `bin\Release\net8.0-windows\win-x64\publish\`:

```powershell
.\build.ps1 -Publish
```

### Opção 2: comandos manuais

```powershell
cd <caminho-do-repositório>
dotnet restore
dotnet build -c Release
dotnet run -c Release
```

Ou abra o executável gerado:

```powershell
.\bin\Release\net8.0-windows\WimManager.exe
```

## Uso rápido

1. Clique em **+ Adicionar** e selecione arquivos `.wim` ou `.esd`.
2. Aguarde a leitura pelo DISM e a verificação de integridade na lista à esquerda.
3. Dê duplo clique nas imagens ou use **>> Adicionar Selecionados a Fila >>**.
4. Defina compressão, formato (WIM/ESD), nome do arquivo e pasta de destino.
5. Clique em **Exportar** e acompanhe o progresso; **Cancelar** interrompe a exportação em andamento.

## Solução de problemas

- **"DISM não disponível"** — Execute o terminal e o aplicativo como Administrador.
- **Falha ao compilar** — Instale o .NET 8 SDK com suporte a desenvolvimento desktop Windows (workload **.NET desktop development** no Visual Studio Installer, se usar o VS).
- **Exportação lenta ou com erro** — Verifique espaço em disco, caminhos válidos e a integridade dos arquivos WIM de origem.

## Estrutura do projeto

- `WimManager.csproj` — Projeto WPF (.NET 8, Windows)
- `MainWindow.xaml` / `MainWindow.xaml.cs` — Interface e lógica (classe `DismEngine`)
- `app.manifest` — Solicita execução como administrador
