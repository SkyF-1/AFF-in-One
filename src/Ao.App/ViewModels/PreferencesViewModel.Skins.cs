using System.Collections.ObjectModel;
using Ao.Core.Skins;

namespace Ao.App.ViewModels;

public sealed partial class PreferencesViewModel
{
    private readonly SkinCatalog _skinCatalog;
    private readonly Action<string>? _previewSkin;
    private readonly Func<string, string?>? _forgetSkin;
    private string _baselineSkin = "";
    private IReadOnlyList<SkinEntry> _skins = Array.Empty<SkinEntry>();
    private int _skinIndex;
    private bool _refreshingSkins;
    private Action? _pendingSkinAction;

    /// <summary>可选皮肤，首项始终是内置的默认外观。</summary>
    public ObservableCollection<string> SkinOptions { get; } = new() { "默认" };

    /// <summary>正在预览的界面皮肤索引。</summary>
    public int SkinIndex
    {
        get => _skinIndex;
        set
        {
            if (_refreshingSkins || value < 0 || value > _skins.Count || value == _skinIndex) return;
            CancelSkinAction();
            _skinIndex = value;
            NotifySkinSelection(preview: true);
        }
    }

    private SkinEntry? SelectedSkin => _skinIndex == 0 ? null : _skins[_skinIndex - 1];

    /// <summary>配置中仅保存标识，不保存文件路径。</summary>
    public string SkinId => SelectedSkin?.Id ?? "";

    /// <summary>皮肤包的作者、版本及来源。</summary>
    public string SkinDetails => SelectedSkin is { } skin
        ? $"{skin.Name}  {skin.Version}  {skin.Author}{Environment.NewLine}{skin.FilePath}"
        : "内置默认外观";

    /// <summary>程序目录中的皮肤仅供读取。</summary>
    public bool CanRemoveSkin => SelectedSkin?.CanRemove == true;

    /// <summary>更新或移除需要单独确认，不能由首选项的默认按钮触发。</summary>
    public bool HasSkinConfirmation => _pendingSkinAction != null;

    /// <summary>待确认的文件操作。</summary>
    public string SkinConfirmation { get; private set; } = "";

    /// <summary>文件操作按钮的文字。</summary>
    public string SkinActionLabel { get; private set; } = "";

    /// <summary>重新读取两个目录，按标识保留选择，并重新加载已更换的同名包。</summary>
    public void RefreshSkins()
    {
        CancelSkinAction();
        LoadSkinOptions(SkinId, preview: true);
    }

    private void LoadSkinOptions(string id, bool preview)
    {
        try { _skins = _skinCatalog.Discover(); }
        catch (Exception ex) when (IsPackageError(ex))
        {
            _skins = Array.Empty<SkinEntry>();
            ErrorMessage = $"读取皮肤列表失败：{ex.Message}";
        }

        // 保持 ItemsSource 不变，列表重建时忽略控件临时发出的选中事件。
        _refreshingSkins = true;
        try
        {
            _skinIndex = 0;
            SkinOptions.Clear();
            SkinOptions.Add("默认");
            for (int i = 0; i < _skins.Count; i++)
            {
                var skin = _skins[i];
                SkinOptions.Add($"{skin.Name}  {skin.Version}");
                if (skin.Id == id) _skinIndex = i + 1;
            }
        }
        finally { _refreshingSkins = false; }
        NotifySkinSelection(preview);
    }

    private void NotifySkinSelection(bool preview)
    {
        OnPropertyChanged(nameof(SkinIndex));
        OnPropertyChanged(nameof(SkinId));
        OnPropertyChanged(nameof(SkinDetails));
        OnPropertyChanged(nameof(CanRemoveSkin));
        if (preview) _previewSkin?.Invoke(SkinId);
    }

    /// <summary>安装并选中新皮肤。已有相同标识的包时先询问。</summary>
    public void RequestSkinImport(string sourcePath)
    {
        CancelSkinAction();
        try
        {
            var package = SkinCatalog.Read(sourcePath);
            var existing = _skinCatalog.Discover().FirstOrDefault(s => s.Id == package.Id);
            void Install()
            {
                var installed = _skinCatalog.Import(sourcePath, overwrite: existing != null, expectedId: package.Id);
                LoadSkinOptions(installed.Id, preview: true);
            }
            if (existing == null) Install();
            else
            {
                string action = existing.CanRemove ? "替换已安装的皮肤包" : "优先使用导入的副本，保留程序目录原件";
                AskSkinAction($"「{existing.Name}」{existing.Version} → 「{package.Name}」{package.Version}。{action}，取消首选项不会撤销。", "确认更新", Install);
            }
        }
        catch (Exception ex) when (IsPackageError(ex)) { ReportSkinImportError(ex.Message); }
    }

    internal void ReportSkinImportError(string message) => ErrorMessage = $"导入皮肤失败：{message}";

    /// <summary>仅在确认后移除用户目录中的选定皮肤包。</summary>
    public void RequestSkinRemoval()
    {
        if (SelectedSkin is not { CanRemove: true } entry) return;
        AskSkinAction($"移除「{entry.Name}」{entry.Version} 的皮肤包？取消首选项不会恢复文件。", "确认移除", () =>
        {
            _skinCatalog.Remove(entry);
            LoadSkinOptions("", preview: true);
            if (_baselineSkin == entry.Id && !_skins.Any(s => s.Id == entry.Id))
            {
                _baselineSkin = "";
                if (_forgetSkin?.Invoke(entry.Id) is { } error)
                    ErrorMessage = $"皮肤已移除，但未能保存默认外观。{error}";
            }
        });
    }

    private void AskSkinAction(string text, string label, Action action)
    {
        SkinConfirmation = text;
        SkinActionLabel = label;
        _pendingSkinAction = action;
        OnPropertyChanged(nameof(SkinConfirmation));
        OnPropertyChanged(nameof(SkinActionLabel));
        OnPropertyChanged(nameof(HasSkinConfirmation));
        Validate();
    }

    /// <summary>立即执行已确认的文件操作。</summary>
    public void ConfirmSkinAction()
    {
        if (_pendingSkinAction is not { } action) return;
        CancelSkinAction();
        try { action(); }
        catch (Exception ex) when (IsPackageError(ex)) { ErrorMessage = $"皮肤操作失败：{ex.Message}"; }
    }

    /// <summary>放弃尚未执行的文件操作。</summary>
    public void CancelSkinAction()
    {
        _pendingSkinAction = null;
        OnPropertyChanged(nameof(HasSkinConfirmation));
        Validate();
    }

    private static bool IsPackageError(Exception ex)
        => ex is IOException or InvalidDataException or UnauthorizedAccessException or ArgumentException or NotSupportedException;
}
