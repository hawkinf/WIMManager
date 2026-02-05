using System;
using System.Collections.Generic;
using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Linq;
using System.Text;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using Microsoft.Win32;

namespace WimManager
{
    // ── Modelos ─────────────────────────────────────────────

    public sealed class WimImage
    {
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public string Description { get; set; } = "";
        public string Size { get; set; } = "";
        public string SourceFile { get; set; } = "";
        // Detalhes completos retornados pelo DISM /Get-WimInfo /Index:N
        public string DetailedInfo { get; set; } = "";
    }

    /// <summary>Item exibido na lista de origem.</summary>
    public sealed class SourceItem : INotifyPropertyChanged
    {
        public string FileName { get; set; } = "";
        public string IndexStr { get; set; } = "";
        public string Name { get; set; } = "";
        public string Size { get; set; } = "";
        public WimImage Image { get; set; } = null!;

        private string _status = "...";
        public string Status
        {
            get => _status;
            set { _status = value; OnProp(nameof(Status)); }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnProp(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    /// <summary>Item exibido na fila de exportacao.</summary>
    public sealed class QueueItem : INotifyPropertyChanged
    {
        private int _order;
        public int Order
        {
            get => _order;
            set { _order = value; OnProp(nameof(Order)); }
        }
        public string FileName { get; set; } = "";
        public int Index { get; set; }
        public string Name { get; set; } = "";
        public WimImage Image { get; set; } = null!;

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnProp(string n) => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(n));
    }

    // ── Motor DISM ──────────────────────────────────────────

    public static class DismEngine
    {
        private static readonly Regex RxIndex = new(
            @"^(?:.*ndice|Index)\s*:\s*(\d+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxName = new(
            @"^(?:Nome|Name)\s*:\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxDesc = new(
            @"^(?:Descri.*?o|Description)\s*:\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxSize = new(
            @"^(?:Tamanho|Size)\s*:\s*(.+)", RegexOptions.IgnoreCase | RegexOptions.Compiled);
        private static readonly Regex RxPercent = new(
            @"(\d+)[.,]?\d*\s*%", RegexOptions.Compiled);

        public static bool IsDismAvailable()
        {
            try
            {
                using var p = new Process();
                p.StartInfo = NewHidden("dism", "/?");
                p.Start();
                p.WaitForExit(5000);
                return p.ExitCode == 0;
            }
            catch { return false; }
        }

        /// <summary>Le as imagens dentro de um arquivo WIM/ESD via DISM.</summary>
        public static List<WimImage> GetWimInfo(string wimPath)
        {
            var images = new List<WimImage>();
            try
            {
                using var p = new Process();
                p.StartInfo = NewHidden("dism", $"/Get-WimInfo /WimFile:\"{wimPath}\"");
                p.Start();
                var stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);

                if (p.ExitCode != 0 || string.IsNullOrWhiteSpace(stdout))
                    return images;

                int? curIdx = null;
                string curName = "", curDesc = "", curSize = "";

                foreach (var raw in stdout.Split('\n'))
                {
                    var line = raw.Trim();
                    if (string.IsNullOrEmpty(line)) continue;

                    var m = RxIndex.Match(line);
                    if (m.Success)
                    {
                        if (curIdx.HasValue)
                            images.Add(new WimImage
                            {
                                Index = curIdx.Value,
                                Name = string.IsNullOrEmpty(curName) ? $"Imagem {curIdx}" : curName,
                                Description = curDesc, Size = curSize, SourceFile = wimPath
                            });
                        curIdx = int.Parse(m.Groups[1].Value);
                        curName = curDesc = curSize = "";
                        continue;
                    }

                    m = RxName.Match(line);
                    if (m.Success) { curName = m.Groups[1].Value.Trim(); continue; }

                    m = RxDesc.Match(line);
                    if (m.Success) { curDesc = m.Groups[1].Value.Trim(); continue; }

                    m = RxSize.Match(line);
                    if (m.Success) { curSize = m.Groups[1].Value.Trim(); continue; }
                }

                if (curIdx.HasValue)
                    images.Add(new WimImage
                    {
                        Index = curIdx.Value,
                        Name = string.IsNullOrEmpty(curName) ? $"Imagem {curIdx}" : curName,
                        Description = curDesc, Size = curSize, SourceFile = wimPath
                    });
            }
            catch { /* silencioso */ }
            return images;
        }

        /// <summary>Exporta uma imagem WIM. Roda em background e reporta progresso.</summary>
        public static async Task<(bool ok, string output)> ExportImageAsync(
            string sourceWim, int sourceIndex, string destFile, string compress,
            Action<int>? onProgress, Action<string>? onLog, CancellationToken ct)
        {
            var sb = new StringBuilder();
            bool success = false;

            await Task.Run(() =>
            {
                using var p = new Process();
                p.StartInfo = NewHidden("dism",
                    $"/Export-Image /SourceImageFile:\"{sourceWim}\" /SourceIndex:{sourceIndex} " +
                    $"/DestinationImageFile:\"{destFile}\" /Compress:{compress} /CheckIntegrity");

                p.Start();

                // Le stderr em paralelo para nao causar deadlock
                var stderrTask = p.StandardError.ReadToEndAsync();

                while (!p.StandardOutput.EndOfStream)
                {
                    if (ct.IsCancellationRequested)
                    {
                        try { p.Kill(true); } catch { }
                        break;
                    }

                    var line = p.StandardOutput.ReadLine();
                    if (string.IsNullOrWhiteSpace(line)) continue;

                    sb.AppendLine(line);
                    onLog?.Invoke(line.Trim());

                    var m = RxPercent.Match(line);
                    if (m.Success)
                        onProgress?.Invoke(int.Parse(m.Groups[1].Value));
                }

                p.WaitForExit(60000);
                success = p.ExitCode == 0;

                // Inclui stderr no output se houve erro
                if (!success)
                {
                    var stderr = stderrTask.GetAwaiter().GetResult();
                    if (!string.IsNullOrWhiteSpace(stderr))
                        sb.AppendLine(stderr);
                }
            }, CancellationToken.None);

            return (success, sb.ToString());
        }

        /// <summary>Detecta o encoding correto do console do Windows.</summary>
        private static Encoding GetOemEncoding()
        {
            try
            {
                Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);
                int oemCp = System.Globalization.CultureInfo.CurrentCulture.TextInfo.OEMCodePage;
                return Encoding.GetEncoding(oemCp);
            }
            catch
            {
                return Encoding.GetEncoding(850);
            }
        }

        /// <summary>Verifica integridade de um arquivo WIM/ESD. Retorna (ok, mensagem).</summary>
        public static (bool ok, string message) CheckIntegrity(string wimPath)
        {
            try
            {
                using var p = new Process();
                p.StartInfo = NewHidden("dism",
                    $"/Get-WimInfo /WimFile:\"{wimPath}\" /CheckIntegrity");
                p.Start();
                var stdout = p.StandardOutput.ReadToEnd();
                var stderr = p.StandardError.ReadToEnd();
                p.WaitForExit(120000); // 2 min max

                if (p.ExitCode == 0)
                    return (true, "OK");

                // Tenta extrair mensagem de erro
                var msg = string.IsNullOrWhiteSpace(stderr) ? stdout : stderr;
                var errMatch = Regex.Match(msg, @"(?:Erro|Error)\s*:\s*(\d+)", RegexOptions.IgnoreCase);
                if (errMatch.Success)
                    return (false, $"Erro {errMatch.Groups[1].Value}");
                return (false, "Erro");
            }
            catch (Exception ex)
            {
                return (false, ex.Message);
            }
        }

        /// <summary>Obtem info detalhada de uma imagem especifica (para exibir ao usuario).</summary>
        public static string GetDetailedInfo(string wimPath, int index)
        {
            try
            {
                using var p = new Process();
                p.StartInfo = NewHidden("dism",
                    $"/Get-WimInfo /WimFile:\"{wimPath}\" /Index:{index}");
                p.Start();
                var stdout = p.StandardOutput.ReadToEnd();
                p.WaitForExit(30000);

                if (p.ExitCode == 0 && !string.IsNullOrWhiteSpace(stdout))
                    return stdout.Trim();

                return "Nao foi possivel obter informacoes detalhadas.";
            }
            catch (Exception ex)
            {
                return $"Erro: {ex.Message}";
            }
        }

        private static ProcessStartInfo NewHidden(string exe, string args)
        {
            var enc = GetOemEncoding();
            return new()
            {
                FileName = exe,
                Arguments = args,
                UseShellExecute = false,
                CreateNoWindow = true,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                StandardOutputEncoding = enc,
                StandardErrorEncoding = enc,
            };
        }
    }

    // ── Janela Principal ────────────────────────────────────

    public partial class MainWindow : Window
    {
        // Listas de dados
        private readonly ObservableCollection<SourceItem> _sourceItems = new();
        private readonly ObservableCollection<QueueItem> _queueItems = new();
        private readonly HashSet<string> _loadedPaths = new();

        // Cancelamento
        private CancellationTokenSource? _cts;
        private bool _isProcessing;

        // Mapa de compressao
        private static readonly string[] CompressValues = { "none", "fast", "maximum", "recovery" };

        public MainWindow()
        {
            InitializeComponent();
            SourceList.ItemsSource = _sourceItems;
            QueueList.ItemsSource = _queueItems;
            CheckDism();
        }

        private void CheckDism()
        {
            if (!DismEngine.IsDismAvailable())
            {
                TxtStatus.Text = "DISM nao disponivel - execute como Administrador";
                MessageBox.Show(
                    "O DISM nao foi encontrado ou nao tem permissao.\nExecute o programa como Administrador.",
                    "DISM", MessageBoxButton.OK, MessageBoxImage.Warning);
            }
        }

        // ── Adicionar arquivos WIM ──────────────────────────

        private async void BtnAddFiles_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new OpenFileDialog
            {
                Title = "Selecionar arquivos WIM/ESD",
                Filter = "Imagens Windows (*.wim;*.esd)|*.wim;*.esd|Todos (*.*)|*.*",
                Multiselect = true,
                InitialDirectory = AppDomain.CurrentDomain.BaseDirectory
            };

            if (dlg.ShowDialog() != true) return;

            TxtStatus.Text = "Lendo informacoes dos arquivos...";

            var newItems = new List<SourceItem>();

            foreach (var path in dlg.FileNames)
            {
                if (_loadedPaths.Contains(path)) continue;
                _loadedPaths.Add(path);

                // Le info em background
                var images = await Task.Run(() => DismEngine.GetWimInfo(path));

                // Fallback: se DISM nao retornou sub-imagens, index=1
                if (images.Count == 0)
                {
                    var fname = Path.GetFileNameWithoutExtension(path);
                    images.Add(new WimImage
                    {
                        Index = 1, Name = fname,
                        Description = "", Size = "",
                        SourceFile = path
                    });
                }

                var fileName = Path.GetFileName(path);
                foreach (var img in images)
                {
                    var item = new SourceItem
                    {
                        FileName = fileName,
                        IndexStr = img.Index.ToString(),
                        Name = img.Name,
                        Size = img.Size,
                        Image = img,
                        Status = "Verificando..."
                    };
                    _sourceItems.Add(item);
                    newItems.Add(item);
                }
            }

            TxtStatus.Text = $"{_sourceItems.Count} imagem(ns) - verificando integridade...";

            // Verifica integridade em background (agrupa por arquivo para nao verificar duplicado)
            var filesToCheck = newItems
                .Select(i => i.Image.SourceFile)
                .Distinct()
                .ToList();

            foreach (var file in filesToCheck)
            {
                var result = await Task.Run(() => DismEngine.CheckIntegrity(file));
                // Atualiza todos os items desse arquivo
                foreach (var item in newItems.Where(i => i.Image.SourceFile == file))
                {
                    item.Status = result.ok ? "OK" : result.message;
                }
            }

            TxtStatus.Text = $"{_sourceItems.Count} imagem(ns) carregada(s) - verificacao concluida";
        }

        // ── Info detalhada ──────────────────────────────────

        private async void BtnInfo_Click(object sender, RoutedEventArgs e)
        {
            if (SourceList.SelectedItem is not SourceItem item)
            {
                MessageBox.Show("Selecione uma imagem para ver as informacoes.",
                    "Info", MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            TxtStatus.Text = "Obtendo informacoes detalhadas...";

            var info = await Task.Run(() =>
                DismEngine.GetDetailedInfo(item.Image.SourceFile, item.Image.Index));

            // Armazena no objeto para cache
            item.Image.DetailedInfo = info;

            TxtStatus.Text = "Pronto";

            // Mostra janela de informacoes
            var infoWin = new Window
            {
                Title = $"Info: {item.FileName} - Indice {item.IndexStr} - {item.Name}",
                Width = 650,
                Height = 520,
                WindowStartupLocation = WindowStartupLocation.CenterOwner,
                Owner = this,
                Background = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#1e1e2e"))
            };

            var grid = new Grid { Margin = new Thickness(16) };
            grid.RowDefinitions.Add(new RowDefinition { Height = new GridLength(1, GridUnitType.Star) });
            grid.RowDefinitions.Add(new RowDefinition { Height = GridLength.Auto });

            var txtBox = new TextBox
            {
                Text = info,
                IsReadOnly = true,
                TextWrapping = TextWrapping.Wrap,
                VerticalScrollBarVisibility = ScrollBarVisibility.Auto,
                Background = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#363650")),
                Foreground = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#e2e2f0")),
                FontFamily = new System.Windows.Media.FontFamily("Consolas"),
                FontSize = 13,
                Padding = new Thickness(10),
                BorderThickness = new Thickness(0)
            };
            Grid.SetRow(txtBox, 0);
            grid.Children.Add(txtBox);

            var btnClose = new Button
            {
                Content = "Fechar",
                Width = 100,
                Margin = new Thickness(0, 10, 0, 0),
                HorizontalAlignment = HorizontalAlignment.Right,
                Padding = new Thickness(14, 6, 14, 6),
                Background = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#4a4a6a")),
                Foreground = new System.Windows.Media.SolidColorBrush(
                    (System.Windows.Media.Color)System.Windows.Media.ColorConverter.ConvertFromString("#e2e2f0")),
                BorderThickness = new Thickness(0),
                Cursor = Cursors.Hand
            };
            btnClose.Click += (_, _) => infoWin.Close();
            Grid.SetRow(btnClose, 1);
            grid.Children.Add(btnClose);

            infoWin.Content = grid;
            infoWin.ShowDialog();
        }

        // ── Remover arquivo da lista de origem ──────────────

        private void BtnRemoveFile_Click(object sender, RoutedEventArgs e)
        {
            var selected = SourceList.SelectedItems.Cast<SourceItem>().ToList();
            if (selected.Count == 0) return;

            foreach (var item in selected)
            {
                _loadedPaths.Remove(item.Image.SourceFile);
                _sourceItems.Remove(item);
            }
            TxtStatus.Text = "Arquivo(s) removido(s)";
        }

        // ── Duplo clique na origem -> adiciona a fila ───────

        private void SourceList_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (SourceList.SelectedItem is not SourceItem item) return;
            AddImageToQueue(item.Image);
        }

        // ── Botao adicionar selecionados ────────────────────

        private void BtnAddToQueue_Click(object sender, RoutedEventArgs e)
        {
            var selected = SourceList.SelectedItems.Cast<SourceItem>().ToList();
            if (selected.Count == 0)
            {
                MessageBox.Show("Selecione as imagens para adicionar a fila.", "Selecao",
                    MessageBoxButton.OK, MessageBoxImage.Information);
                return;
            }

            int added = 0;
            foreach (var item in selected)
            {
                if (AddImageToQueue(item.Image))
                    added++;
            }

            TxtStatus.Text = added > 0
                ? $"{added} imagem(ns) adicionada(s) a fila"
                : "Nenhuma imagem nova (ja estao na fila)";
        }

        private bool AddImageToQueue(WimImage img)
        {
            // Verifica duplicata
            if (_queueItems.Any(q => q.Image.SourceFile == img.SourceFile && q.Image.Index == img.Index))
                return false;

            _queueItems.Add(new QueueItem
            {
                Order = _queueItems.Count + 1,
                FileName = Path.GetFileName(img.SourceFile),
                Index = img.Index,
                Name = img.Name,
                Image = img
            });
            TxtCount.Text = $"{_queueItems.Count} imagem(ns)";
            return true;
        }

        // ── Duplo clique na fila -> remove ──────────────────

        private void QueueList_DoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (QueueList.SelectedItem is not QueueItem item) return;
            _queueItems.Remove(item);
            RenumberQueue();
            TxtStatus.Text = $"Removido: {item.Name}";
        }

        private void BtnRemoveFromQueue_Click(object sender, RoutedEventArgs e)
        {
            if (QueueList.SelectedItem is not QueueItem item) return;
            _queueItems.Remove(item);
            RenumberQueue();
            TxtStatus.Text = $"Removido: {item.Name}";
        }

        private void BtnClearQueue_Click(object sender, RoutedEventArgs e)
        {
            if (_queueItems.Count == 0) return;
            if (MessageBox.Show("Limpar toda a fila?", "Confirmar",
                MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes) return;
            _queueItems.Clear();
            RenumberQueue();
            TxtStatus.Text = "Fila limpa";
        }

        private void RenumberQueue()
        {
            for (int i = 0; i < _queueItems.Count; i++)
                _queueItems[i].Order = i + 1;
            TxtCount.Text = $"{_queueItems.Count} imagem(ns)";
        }

        // ── Reordenacao ─────────────────────────────────────

        private void BtnMoveUp_Click(object sender, RoutedEventArgs e) => MoveItem(-1);
        private void BtnMoveDown_Click(object sender, RoutedEventArgs e) => MoveItem(+1);

        private void BtnMoveTop_Click(object sender, RoutedEventArgs e)
        {
            if (QueueList.SelectedItem is not QueueItem item) return;
            int i = _queueItems.IndexOf(item);
            if (i <= 0) return;
            _queueItems.Move(i, 0);
            RenumberQueue();
            QueueList.SelectedItem = item;
            QueueList.ScrollIntoView(item);
        }

        private void BtnMoveBottom_Click(object sender, RoutedEventArgs e)
        {
            if (QueueList.SelectedItem is not QueueItem item) return;
            int i = _queueItems.IndexOf(item);
            if (i < 0 || i >= _queueItems.Count - 1) return;
            _queueItems.Move(i, _queueItems.Count - 1);
            RenumberQueue();
            QueueList.SelectedItem = item;
            QueueList.ScrollIntoView(item);
        }

        private void MoveItem(int dir)
        {
            if (QueueList.SelectedItem is not QueueItem item) return;
            int i = _queueItems.IndexOf(item);
            int j = i + dir;
            if (j < 0 || j >= _queueItems.Count) return;
            _queueItems.Move(i, j);
            RenumberQueue();
            QueueList.SelectedItem = item;
            QueueList.ScrollIntoView(item);
        }

        // ── Formato e Compressao ────────────────────────────

        private void FormatChanged(object sender, RoutedEventArgs e)
        {
            if (TxtExt == null) return; // durante init
            bool isEsd = RbEsd.IsChecked == true;
            TxtExt.Text = isEsd ? ".esd" : ".wim";
            if (isEsd)
            {
                CmbCompress.SelectedIndex = 3; // Recovery
                TxtFormatNote.Text = "Compressao definida para Recovery (ESD)";
            }
            else
            {
                TxtFormatNote.Text = "Para ESD, recomenda-se compressao Recovery";
            }
        }

        private void CmbCompress_Changed(object sender, SelectionChangedEventArgs e) { }

        // ── Selecionar pasta destino ────────────────────────

        private void BtnSelectFolder_Click(object sender, RoutedEventArgs e)
        {
            var dlg = new System.Windows.Forms.FolderBrowserDialog
            {
                Description = "Selecionar pasta de destino",
                UseDescriptionForTitle = true,
                InitialDirectory = string.IsNullOrEmpty(TxtDestFolder.Text)
                    ? AppDomain.CurrentDomain.BaseDirectory
                    : TxtDestFolder.Text
            };
            if (dlg.ShowDialog() == System.Windows.Forms.DialogResult.OK)
                TxtDestFolder.Text = dlg.SelectedPath;
        }

        // ── Exportacao ──────────────────────────────────────

        private async void BtnExport_Click(object sender, RoutedEventArgs e)
        {
            // Validacao
            if (_queueItems.Count == 0)
            {
                MessageBox.Show("Adicione pelo menos uma imagem a fila.", "Aviso",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var destName = TxtDestName.Text.Trim();
            if (string.IsNullOrEmpty(destName))
            {
                MessageBox.Show("Informe o nome do arquivo de destino.", "Aviso",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var destFolder = TxtDestFolder.Text.Trim();
            if (string.IsNullOrEmpty(destFolder) || !Directory.Exists(destFolder))
            {
                MessageBox.Show("Selecione uma pasta de destino valida.", "Aviso",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
                return;
            }

            var ext = RbEsd.IsChecked == true ? "esd" : "wim";
            var destFile = Path.Combine(destFolder, $"{destName}.{ext}");

            if (File.Exists(destFile))
            {
                if (MessageBox.Show($"O arquivo ja existe:\n{destFile}\n\nContinuar?",
                    "Arquivo existente", MessageBoxButton.YesNo, MessageBoxImage.Question) != MessageBoxResult.Yes)
                    return;
            }

            var compress = CompressValues[Math.Clamp(CmbCompress.SelectedIndex, 0, 3)];

            // Verifica integridade antes de exportar
            UpdateUI("Verificando integridade dos arquivos...", 0, "0%");
            var filesToVerify = _queueItems.Select(q => q.Image.SourceFile).Distinct().ToList();
            var badFiles = new List<string>();

            for (int v = 0; v < filesToVerify.Count; v++)
            {
                var file = filesToVerify[v];
                UpdateUI($"Verificando {Path.GetFileName(file)}...",
                    (v * 100.0) / filesToVerify.Count, null);

                var check = await Task.Run(() => DismEngine.CheckIntegrity(file));
                if (!check.ok)
                    badFiles.Add($"{Path.GetFileName(file)}: {check.message}");
            }

            if (badFiles.Count > 0)
            {
                var msg = "Os seguintes arquivos falharam na verificacao de integridade:\n\n" +
                          string.Join("\n", badFiles) +
                          "\n\nDeseja continuar mesmo assim?";
                if (MessageBox.Show(msg, "Integridade",
                    MessageBoxButton.YesNo, MessageBoxImage.Warning) != MessageBoxResult.Yes)
                {
                    UpdateUI("Exportacao cancelada - falha na integridade", 0, "0%");
                    return;
                }
            }

            // Prepara UI
            _isProcessing = true;
            _cts = new CancellationTokenSource();
            BtnExport.IsEnabled = false;
            BtnCancel.IsEnabled = true;

            var total = _queueItems.Count;
            var errors = new List<string>();

            // Copia a lista para evitar problemas de thread
            var items = _queueItems.Select(q => q.Image).ToArray();

            for (int i = 0; i < items.Length; i++)
            {
                if (_cts.IsCancellationRequested) break;

                var img = items[i];
                var label = $"[{i + 1}/{total}] {img.Name}";
                int idx = i; // captura para closure

                UpdateUI($"Exportando {label}...", null, null);

                var (ok, output) = await DismEngine.ExportImageAsync(
                    img.SourceFile, img.Index, destFile, compress,
                    pct =>
                    {
                        double global = ((idx * 100.0) + pct) / total;
                        Dispatcher.BeginInvoke(() =>
                        {
                            Progress.Value = global;
                            TxtPercent.Text = $"{global:F0}%";
                        });
                    },
                    line => Dispatcher.BeginInvoke(() =>
                        TxtStatus.Text = $"{label}: {(line.Length > 80 ? line[..80] : line)}"
                    ),
                    _cts.Token);

                if (!ok)
                    errors.Add($"{img.Name}: {(output.Length > 200 ? output[..200] : output)}");
            }

            // Finaliza
            _isProcessing = false;
            BtnExport.IsEnabled = true;
            BtnCancel.IsEnabled = false;

            if (_cts.IsCancellationRequested)
            {
                UpdateUI("Cancelado", 0, "0%");
            }
            else if (errors.Count > 0)
            {
                UpdateUI($"Concluido com {errors.Count} erro(s)", 100, "100%");
                MessageBox.Show($"Erros:\n\n{string.Join("\n", errors)}", "Erros",
                    MessageBoxButton.OK, MessageBoxImage.Warning);
            }
            else
            {
                UpdateUI($"Exportacao concluida! -> {destFile}", 100, "100%");
                MessageBox.Show($"Concluido!\n{total} imagem(ns) -> {destFile}", "Sucesso",
                    MessageBoxButton.OK, MessageBoxImage.Information);
            }

            _cts?.Dispose();
            _cts = null;
        }

        private void BtnCancel_Click(object sender, RoutedEventArgs e)
        {
            if (!_isProcessing) return;
            if (MessageBox.Show("Cancelar exportacao?", "Cancelar",
                MessageBoxButton.YesNo, MessageBoxImage.Question) == MessageBoxResult.Yes)
            {
                _cts?.Cancel();
            }
        }

        private void UpdateUI(string? status, double? progress, string? pct)
        {
            Dispatcher.BeginInvoke(() =>
            {
                if (status != null) TxtStatus.Text = status;
                if (progress.HasValue) Progress.Value = progress.Value;
                if (pct != null) TxtPercent.Text = pct;
            });
        }
    }
}
