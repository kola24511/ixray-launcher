using System;
using System.Collections.ObjectModel;
using System.IO;
using System.Linq;
using System.Text.Json;
using CommunityToolkit.Mvvm.ComponentModel;
using CommunityToolkit.Mvvm.Input;
using IXRay.Launcher.Core;

namespace IXRay.Launcher.ViewModels;

public partial class MainWindowViewModel : ViewModelBase
{
    private readonly ProfileStore store = new();
    private bool loadFailed;
    public ObservableCollection<GameProfile> Profiles { get; } = [];
    public string[] Games { get; } = ["cop", "cs", "soc"];
    [ObservableProperty] private GameProfile? selectedProfile;
    [ObservableProperty] private string profileName = "";
    [ObservableProperty] private string gameId = "cop";
    [ObservableProperty] private string gamePath = "";
    [ObservableProperty] private string workflowRunUrl = "";
    [ObservableProperty] private string status = "Создайте профиль для тестовой сборки игры";

    public MainWindowViewModel()
    {
        try
        {
            foreach (var profile in store.Load()) Profiles.Add(profile);
            SelectedProfile = Profiles.FirstOrDefault();
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException or JsonException)
        {
            loadFailed = true;
            Status = $"Ошибка чтения профилей — {exception.Message}";
        }
    }

    partial void OnSelectedProfileChanged(GameProfile? value)
    {
        ProfileName = value?.Name ?? "";
        GameId = value?.GameId ?? "cop";
        GamePath = value?.GamePath ?? "";
        WorkflowRunUrl = value?.WorkflowRunUrl ?? "";
    }

    [RelayCommand]
    private void NewProfile()
    {
        SelectedProfile = null;
        ProfileName = "";
        GameId = "cop";
        GamePath = "";
        WorkflowRunUrl = "";
        Status = "Новый профиль";
    }

    [RelayCommand]
    private void SaveProfile()
    {
        if (loadFailed) { Status = "Сначала устраните ошибку чтения профилей"; return; }
        if (string.IsNullOrWhiteSpace(ProfileName)) { Status = "Укажите имя профиля"; return; }
        var runUrl = WorkflowRunUrl.Trim();
        if (runUrl.Length > 0 && (!Uri.TryCreate(runUrl, UriKind.Absolute, out var uri)
            || uri.Scheme != "https" || uri.Host != "github.com"
            || !System.Text.RegularExpressions.Regex.IsMatch(uri.AbsolutePath,
                @"^/[^/]+/[^/]+/actions/runs/\d+/?$")))
        {
            Status = "Укажите ссылку https://github.com/owner/repo/actions/runs/123";
            return;
        }
        var profile = new GameProfile
        {
            Id = SelectedProfile?.Id ?? Guid.NewGuid().ToString("N"),
            Name = ProfileName.Trim(), GameId = GameId,
            GamePath = GamePath.Trim(), WorkflowRunUrl = runUrl
        };
        var updated = Profiles.Where(item => item.Id != profile.Id).Append(profile).ToList();
        try
        {
            store.Save(updated);
            Profiles.Clear();
            foreach (var item in updated) Profiles.Add(item);
            SelectedProfile = profile;
            Status = "Профиль сохранён";
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
        {
            Status = $"Не удалось сохранить профиль — {exception.Message}";
        }
    }
}
