using System.Text.Json;
using Microsoft.UI.Windowing;
using Windows.Graphics;

namespace BudgetApp.Maui.WinUI;

/// <summary>
/// Persists the Windows window bounds (position/size) and maximized state to
/// FileSystem.AppDataDirectory so they survive app restarts and debugger stops.
/// </summary>
public static class WindowStatePersistence
{
    private const int MinDimension = 200;
    private const int MinVisibleMargin = 50;

    private static readonly JsonSerializerOptions JsonOptions = new() { WriteIndented = true };
    private static readonly string StateFilePath = Path.Combine(FileSystem.AppDataDirectory, "window_state.json");

    private sealed class WindowState
    {
        public int X { get; set; }
        public int Y { get; set; }
        public int Width { get; set; }
        public int Height { get; set; }
        public bool IsMaximized { get; set; }
    }

    public static void Attach(Microsoft.UI.Xaml.Window nativeWindow)
    {
        var appWindow = nativeWindow.AppWindow;
        if (appWindow?.Presenter is not OverlappedPresenter presenter)
        {
            return;
        }

        var iconPath = Path.Combine(AppContext.BaseDirectory, "appicon.ico");
        if (File.Exists(iconPath))
        {
            appWindow.SetIcon(iconPath);
        }

        var saved = LoadState();
        var currentState = saved ?? new WindowState
        {
            X = appWindow.Position.X,
            Y = appWindow.Position.Y,
            Width = appWindow.Size.Width,
            Height = appWindow.Size.Height,
            IsMaximized = presenter.State == OverlappedPresenterState.Maximized
        };

        var isRestoring = true;
        try
        {
            if (saved is not null)
            {
                if (saved.Width >= MinDimension && saved.Height >= MinDimension)
                {
                    var rect = EnsureVisible(new RectInt32(saved.X, saved.Y, saved.Width, saved.Height));
                    currentState.X = rect.X;
                    currentState.Y = rect.Y;
                    currentState.Width = rect.Width;
                    currentState.Height = rect.Height;
                    appWindow.MoveAndResize(rect);
                }

                if (saved.IsMaximized)
                {
                    presenter.Maximize();
                }
            }
        }
        finally
        {
            isRestoring = false;
        }

        appWindow.Changed += (_, args) =>
        {
            if (isRestoring)
            {
                return;
            }

            if (presenter.State == OverlappedPresenterState.Minimized)
            {
                return;
            }

            if (presenter.State == OverlappedPresenterState.Restored)
            {
                if ((args.DidPositionChange || args.DidSizeChange || args.DidPresenterChange)
                    && appWindow.Size.Width >= MinDimension
                    && appWindow.Size.Height >= MinDimension)
                {
                    currentState.X = appWindow.Position.X;
                    currentState.Y = appWindow.Position.Y;
                    currentState.Width = appWindow.Size.Width;
                    currentState.Height = appWindow.Size.Height;
                }

                currentState.IsMaximized = false;

                if (args.DidPresenterChange)
                {
                    SaveState(currentState);
                }
            }
            else if (presenter.State == OverlappedPresenterState.Maximized)
            {
                currentState.IsMaximized = true;

                if (args.DidPresenterChange)
                {
                    SaveState(currentState);
                }
            }
        };

        appWindow.Closing += (_, _) => SaveState(currentState);
    }

    private static RectInt32 EnsureVisible(RectInt32 rect)
    {
        var displayArea = DisplayArea.GetFromRect(rect, DisplayAreaFallback.Primary);
        var workArea = displayArea.WorkArea;

        var visibleWidth = Math.Min(rect.X + rect.Width, workArea.X + workArea.Width) - Math.Max(rect.X, workArea.X);
        var visibleHeight = Math.Min(rect.Y + rect.Height, workArea.Y + workArea.Height) - Math.Max(rect.Y, workArea.Y);

        if (visibleWidth >= MinVisibleMargin && visibleHeight >= MinVisibleMargin)
        {
            return rect;
        }

        var width = Math.Min(rect.Width, workArea.Width);
        var height = Math.Min(rect.Height, workArea.Height);
        var x = workArea.X + (workArea.Width - width) / 2;
        var y = workArea.Y + (workArea.Height - height) / 2;
        return new RectInt32(x, y, width, height);
    }

    private static WindowState? LoadState()
    {
        if (!File.Exists(StateFilePath))
        {
            return null;
        }

        try
        {
            var json = File.ReadAllText(StateFilePath);
            return JsonSerializer.Deserialize<WindowState>(json);
        }
        catch
        {
            return null;
        }
    }

    private static void SaveState(WindowState state)
    {
        try
        {
            var dir = Path.GetDirectoryName(StateFilePath);
            if (!string.IsNullOrEmpty(dir))
            {
                Directory.CreateDirectory(dir);
            }

            var json = JsonSerializer.Serialize(state, JsonOptions);
            File.WriteAllText(StateFilePath, json);
        }
        catch
        {
            // Never fail window events or closing due to persistence IO errors.
        }
    }
}
