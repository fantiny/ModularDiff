using System.IO;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using ModularDiff.Contracts;
using ModularDiff.Gui.Controls;

namespace ModularDiff.Gui;

public partial class MainWindow
{
    private async void SmokeTest(object sender, RoutedEventArgs e)
    {
        int exit = 0;
        try
        {
            if (_plugins.Diagnostics.Count != 0) throw new InvalidOperationException(string.Join("; ", _plugins.Diagnostics));
            await CompareAsync();
            if (_folderResult is null && _fileResult is null) throw new InvalidOperationException("No comparison result: " + Status.Text);
            string? screenshot = Arg("--screenshot");
            if (_folderResult is not null)
            {
                if (_folderResult.HasErrors || !ReferenceEquals(LeftFolders.Rows, RightFolders.Rows)) throw new InvalidOperationException("Folder panes are not aligned.");
                // Path bar Enter: invalid / mixed kinds restore committed paths and keep the result.
                string okLeft = LeftPath.Text, okRight = RightPath.Text;
                LeftPath.Text = Path.Combine(okLeft, "__no_such_path__");
                await CommitPathBarAsync();
                if (!string.Equals(LeftPath.Text, okLeft, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(RightPath.Text, okRight, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Invalid path-bar Enter must restore committed paths.");
                if (_folderResult is null) throw new InvalidOperationException("Invalid path-bar Enter must not clear the comparison.");
                string? rightFile = Directory.EnumerateFiles(okRight, "*", SearchOption.AllDirectories).FirstOrDefault();
                if (rightFile is not null)
                {
                    LeftPath.Text = okLeft;
                    RightPath.Text = rightFile;
                    await CommitPathBarAsync();
                    if (!string.Equals(LeftPath.Text, okLeft, StringComparison.OrdinalIgnoreCase)
                        || !string.Equals(RightPath.Text, okRight, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("File+directory path-bar Enter must restore committed paths.");
                }
                await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
                if (screenshot is not null) SaveScreenshot(screenshot);
                var folder = FolderRows.FirstOrDefault(n => n.IsDirectory);
                if (folder is not null)
                {
                    if (!folder.IsExpanded) Folder.ToggleCommand.Execute(folder); // trees start collapsed
                    int expanded = FolderRows.Count; Folder.ToggleCommand.Execute(folder);
                    if (FolderRows.Count >= expanded) throw new InvalidOperationException("Collapse did not hide descendants.");
                    Folder.ToggleCommand.Execute(folder);
                }
                Folder.ExpandAllCommand.Execute(null); // need nested files visible for open/tab checks
                FolderFilter.SelectedIndex = 1;
                if (FolderRows.Any(n => !n.IsDirectory && n.Status == FileStatus.Equal)) throw new InvalidOperationException("Difference filter failed.");
                FolderFilter.SelectedIndex = 0;
                var node = FolderRows.FirstOrDefault(n => !n.IsDirectory && n.Status == FileStatus.Modified && n.Name.EndsWith(".cs", StringComparison.OrdinalIgnoreCase)) ?? FolderRows.First(n => !n.IsDirectory);
                LeftFolders.SelectedItem = node;
                await OpenNode(node);
                if (_textFile is null) throw new InvalidOperationException("Opening directory file failed.");
                if (!Comparison.IsTextView) throw new InvalidOperationException("OpenNode must switch to the text view.");
                if (_textSessions.Count != 1) throw new InvalidOperationException("First folder file open must create exactly one text tab.");
                string firstLeft = Path.Combine(_folderResult.LeftPath, node.RelativePath);
                if (!string.Equals(_textSessions[0].LeftPath, firstLeft, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("First text tab stored the wrong left path.");
                // Second distinct file must open as an independent tab (not reuse/clobber the first).
                var node2 = FolderRows.FirstOrDefault(n => !n.IsDirectory && !ReferenceEquals(n, node) && n.Status != FileStatus.Equal)
                    ?? FolderRows.FirstOrDefault(n => !n.IsDirectory && !ReferenceEquals(n, node));
                if (node2 is not null)
                {
                    await OpenNode(node2);
                    if (_textSessions.Count != 2)
                        throw new InvalidOperationException($"Expected 2 independent file tabs, got {_textSessions.Count}.");
                    string secondLeft = Path.Combine(_folderResult.LeftPath, node2.RelativePath);
                    if (!string.Equals(_textSessions[0].LeftPath, firstLeft, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Opening a second file corrupted the first tab's path identity.");
                    if (!string.Equals(_textSessions[1].LeftPath, secondLeft, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Second text tab stored the wrong left path.");
                    await SwitchToSession(_textSessions[0]);
                    if (!string.Equals(LeftPath.Text, firstLeft, StringComparison.OrdinalIgnoreCase))
                        throw new InvalidOperationException("Switching back to the first tab did not restore its paths.");
                    // 用户场景回归:普通点击(无修饰键)左右各选一个不同文件 → 打开必须是跨文件比较,
                    // 绝不允许退化成"最后一个文件 vs 它自己"(旧镜像选择的行为)。
                    if (node.LeftExists && node2.RightExists
                        && !string.Equals(node.RelativePath, node2.RelativePath, StringComparison.OrdinalIgnoreCase))
                    {
                        SetView(false);
                        UpdateLayout();
                        // Through the gestures themselves, with real pointer messages: a click picks the left
                        // file, a double-click picks the right one and opens the pair.
                        await ClickRow(LeftFolders, node);
                        await ClickRow(RightFolders, node2, clicks: 2);
                        string crossLeft = Path.Combine(_folderResult.LeftPath, node.RelativePath);
                        string crossRight = Path.Combine(_folderResult.RightPath, node2.RelativePath);
                        await Until(() => Comparison.IsTextView && _textSessions.Count >= 3
                            && string.Equals(LeftPath.Text, crossLeft, StringComparison.OrdinalIgnoreCase)
                            && string.Equals(RightPath.Text, crossRight, StringComparison.OrdinalIgnoreCase),
                            "the double-clicked pair to open");
                        if (!string.Equals(LeftPath.Text, crossLeft, StringComparison.OrdinalIgnoreCase)
                            || !string.Equals(RightPath.Text, crossRight, StringComparison.OrdinalIgnoreCase))
                            throw new InvalidOperationException("Cross-name folder open did not load the selected left/right files.");
                        if (_textSessions.Count < 3)
                            throw new InvalidOperationException("Cross-name compare must open as its own tab.");
                        await SwitchToSession(_textSessions[0]); // restore paired file for final hunk checks
                    }
                }
                LeftFolders.SelectedItem = RightFolders.SelectedItem = node;
                SetView(false);
                if (!string.Equals(LeftPath.Text, _folderResult.LeftPath, StringComparison.OrdinalIgnoreCase)
                    || !string.Equals(RightPath.Text, _folderResult.RightPath, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidOperationException("Returning to folder view must restore directory roots in the path bar.");
                if (Status.Hunk.Length > 0)
                    throw new InvalidOperationException("Folder view must clear file hunk status.");
                if (!OpenButton.IsEnabled || PreviousFileButton.IsEnabled || NextFileButton.IsEnabled)
                    throw new InvalidOperationException("Folder view toolbar enablement is wrong (Open on, Prev/Next off).");
                if (SaveLeftButton.IsEnabled || SaveRightButton.IsEnabled)
                    throw new InvalidOperationException("Folder view must disable path-bar save buttons.");
                if (!ReferenceEquals(LeftFolders.SelectedItem, node) || !ReferenceEquals(RightFolders.SelectedItem, node))
                    throw new InvalidOperationException("Folder selection was lost.");
                await SwitchToSession(_textSessions[0]);
                if (!string.Equals(LeftPath.Text, _textSessions[0].LeftPath, StringComparison.OrdinalIgnoreCase)
                    || OpenButton.IsEnabled || !PreviousFileButton.IsEnabled)
                    throw new InvalidOperationException("Returning to a file tab must restore file paths and text-toolbar enablement.");
                if (screenshot is not null) screenshot = Path.Combine(Path.GetDirectoryName(screenshot)!, Path.GetFileNameWithoutExtension(screenshot) + ".text.png");
            }
            if (_presentation is null || !ReferenceEquals(LeftCode.Rows, RightCode.Rows)) throw new InvalidOperationException("Text panes do not share aligned rows.");
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            LeftCode.SetVerticalOffset(LeftCode.RowHeight * 5);
            if (Math.Abs(LeftCode.VerticalOffset - RightCode.VerticalOffset) > .1) throw new InvalidOperationException("Vertical scrolling is not synchronized.");
            LeftCode.SetVerticalOffset(0);
            if (_presentation.Hunks.Count > 0)
            {
                await NavigateHunk(1);
                if (_currentHunk != 0) throw new InvalidOperationException("First-hunk navigation failed.");
                int last = _presentation.Hunks.Count - 1;
                await NavigateHunk(-1);
                if (_currentHunk != last) throw new InvalidOperationException("Previous-hunk wrap failed.");
            }
            Text.FilterIndex = 2; await Text.BuildPresentationAsync();
            if (LeftCode.Rows.Any(r => !r.IsDifferent && r.HiddenLines == 0 && r.Left is null && r.Right is null)) throw new InvalidOperationException("Invalid context row.");
            Text.FilterIndex = 0; await Text.BuildPresentationAsync();
            await Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ApplicationIdle);
            if (screenshot is not null) SaveScreenshot(screenshot);
            File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "smoke-result.json"), System.Text.Json.JsonSerializer.Serialize(new { success = true, folderRows = FolderRows.Count, alignedRows = _presentation?.Rows.Count, hunks = _presentation?.Hunks.Count }));
            // 标签页批量关闭回归:关闭其他只剩当前 → 关闭全部必须落在一个两侧空白的比较页上。
            if (_textSessions.Count >= 2)
            {
                var keep = _textSessions[0];
                await CloseOtherTabs(keep);
                if (_textSessions.Count != 1 || !ReferenceEquals(_textSessions[0], keep))
                    throw new InvalidOperationException("CloseOtherTabs must leave exactly the kept tab.");
                await CloseAllTabs();
                if (_textSessions.Count != 1 || _textSessions[0].LeftPath.Length > 0 || _textSessions[0].RightPath.Length > 0)
                    throw new InvalidOperationException("CloseAllTabs must leave exactly one blank tab.");
            }
            // 文本视图下 chrome 最全(含文字工具栏),先在这里跑语言切换;随后验证路径框与标签页宽度。
            await LocalizationSmokeAsync(screenshot);
            await PathBarAndTabChromeSmokeAsync();
        }
        catch (Exception ex) { exit = 2; File.WriteAllText(Path.Combine(AppContext.BaseDirectory, "smoke-error.txt"), ex.ToString()); }
        Application.Current.Shutdown(exit);
    }
}
