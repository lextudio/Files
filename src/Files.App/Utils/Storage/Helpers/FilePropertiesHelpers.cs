// Copyright (c) Files Community
// Licensed under the MIT License.

using CommunityToolkit.WinUI;
using Files.App.Views.Properties;
using Microsoft.UI;
using Microsoft.UI.Windowing;
using Microsoft.UI.Xaml;
using Microsoft.UI.Xaml.Controls;
using Microsoft.UI.Xaml.Media.Animation;
using System.Collections.Concurrent;
using Windows.Graphics;
#if WINDOWS
using Windows.Win32;
#endif

namespace Files.App.Utils.Storage
{
	/// <summary>
	/// Represents a helper class that helps users open and handle item properties window
	/// </summary>
	public static class FilePropertiesHelpers
	{
		private static IAppThemeModeService AppThemeModeService { get; } = Ioc.Default.GetRequiredService<IAppThemeModeService>();

		/// <summary>
		/// Get window handle (hWnd) of the given properties window instance
		/// </summary>
		/// <param name="w">Window instance</param>
		/// <returns></returns>
		public static nint GetWindowHandle(Window w)
			=> WinRT.Interop.WindowNative.GetWindowHandle(w);

		private static TaskCompletionSource? PropertiesWindowsClosingTCS;
		private static readonly BlockingCollection<WindowEx> WindowCache = [];

		/// <summary>
		/// Open properties window
		/// </summary>
		/// <param name="associatedInstance">Associated main window instance</param>
		public static void OpenPropertiesWindow(IShellPage associatedInstance)
		{
			if (associatedInstance is null)
				return;

			object item;

			var page = associatedInstance.SlimContentPage;

			// Item(s) selected
			if (page is not null && page.IsItemSelected)
			{
				// Selected item(s)
				item = page.SelectedItems?.Count is 1
					? page.SelectedItem!
					: page.SelectedItems!;
			}
			// No items selected
			else
			{
				// Instance's current folder
				var folder = associatedInstance.ShellViewModel?.CurrentFolder;
				if (folder is null)
					return;

				item = folder;

				var drivesViewModel = Ioc.Default.GetRequiredService<DrivesViewModel>();
				var drives = drivesViewModel.Drives;
				foreach (var drive in drives)
				{
					// Current folder is drive
					if (drive.Id.Equals(folder.ItemPath))
					{
						item = drive;
						break;
					}
				}
			}

			OpenPropertiesWindow(item, associatedInstance);
		}

		/// <summary>
		/// Open properties window with an explicitly specified item
		/// </summary>
		/// <param name="item">An item to view properties</param>
		/// <param name="associatedInstance">Associated main window instance</param>
		/// <param name="defaultPage">The page to show when opening the window</param>
		public static void OpenPropertiesWindow(object item, IShellPage associatedInstance, PropertiesNavigationViewItemType defaultPage = PropertiesNavigationViewItemType.General)
		{
			if (item is null)
				return;

			var frame = new Frame
			{
				RequestedTheme = AppThemeModeService.AppThemeMode
			};

			// A cached window may have been destroyed without a cancellable close, e.g. by
			// an aborted session end; its AppWindow property returns null, so discard it
			if (!WindowCache.TryTake(out var propertiesWindow) || propertiesWindow.AppWindow is null)
			{
				propertiesWindow = new(460, 550);
				propertiesWindow.Closed += PropertiesWindow_Closed;
			}

			var width = Math.Max(1, Convert.ToInt32(800 * App.AppModel.AppWindowDPI));
			var height = Math.Max(1, Convert.ToInt32(500 * App.AppModel.AppWindowDPI));

			propertiesWindow.AppWindow.Resize(new SizeInt32 { Width = width, Height = height });
			propertiesWindow.IsMinimizable = false;
			propertiesWindow.IsMaximizable = false;
			propertiesWindow.Content = frame;
			if (!OperatingSystem.IsLinux())
				propertiesWindow.SystemBackdrop = new AppSystemBackdrop(true);

			var appWindow = propertiesWindow.AppWindow;
			appWindow.Title = Strings.Properties.GetLocalizedResource();
			appWindow.TitleBar.ExtendsContentIntoTitleBar = !OperatingSystem.IsLinux();
			appWindow.TitleBar.ButtonBackgroundColor = Colors.Transparent;
			appWindow.TitleBar.ButtonInactiveBackgroundColor = Colors.Transparent;

			appWindow.SetIcon(AppLifecycleHelper.AppIconPath);

			// Resolves "use system setting" the same way the main window does (Uno has no system theme tracking)
			if (OperatingSystem.IsLinux())
				AppThemeModeService.SetAppThemeMode(propertiesWindow, appWindow.TitleBar, AppThemeModeService.AppThemeMode, false);

			frame.Navigate(
				typeof(MainPropertiesPage),
				new PropertiesPageNavigationParameter
				{
					CancellationTokenSource = new(),
					Parameter = item,
					AppInstance = associatedInstance,
					Window = propertiesWindow
				},
				new SuppressNavigationTransitionInfo());

			if (App.AppModel.IncrementPropertiesWindowCount() == 1)
				PropertiesWindowsClosingTCS = new();

			// WINUI3: Move window to cursor position (the window manager places the window on Linux)
			var pointerPosition = default(System.Drawing.Point);
#if WINDOWS
			if (!OperatingSystem.IsLinux())
				PInvoke.GetCursorPos(out pointerPosition);
#endif

			// Null when no display is available, e.g. while monitors are detached
			var displayArea = OperatingSystem.IsLinux()
				? null
				: DisplayArea.GetFromPoint(new PointInt32 { X = pointerPosition.X, Y = pointerPosition.Y }, DisplayAreaFallback.Nearest);
			if (displayArea is not null)
			{
				var appWindowPos = new PointInt32
				{
					X = displayArea.WorkArea.X
						+ Math.Max(0, Math.Min(displayArea.WorkArea.Width - appWindow.Size.Width, pointerPosition.X - displayArea.WorkArea.X)),
					Y = displayArea.WorkArea.Y
						+ Math.Max(0, Math.Min(displayArea.WorkArea.Height - appWindow.Size.Height, pointerPosition.Y - displayArea.WorkArea.Y)),
				};

				appWindow.Move(appWindowPos);
			}

			appWindow.Show();

			if (OperatingSystem.IsLinux() && associatedInstance is FrameworkElement ownerElement &&
				ownerElement.FindAscendant<MainPage>() is { } ownerPage)
			{
				ownerPage.UpdatePropertiesBackdrop(true);
				propertiesWindow.Closed += (_, _) => ownerPage.UpdatePropertiesBackdrop(false);
			}

			(frame.Content as MainPropertiesPage)?.TryNavigateToPage(defaultPage);
		}

		// Destruction of Window objects seems to cause access violation. (#12057)
		// So instead of destroying the Window object, cache it and reuse it as a workaround.
		private static void PropertiesWindow_Closed(object sender, WindowEventArgs args)
		{
			// Hiding a cached window does not work on X11 (it stays mapped with empty content), so close it for real there
			if (!OperatingSystem.IsLinux() && !App.AppModel.IsMainWindowClosed && sender is WindowEx window)
			{
				args.Handled = true;

				window.AppWindow.Hide();
				window.Content = null;
				WindowCache.Add(window);
			}

			if (App.AppModel.DecrementPropertiesWindowCount() == 0)
			{
				PropertiesWindowsClosingTCS?.TrySetResult();
				PropertiesWindowsClosingTCS = null;
			}
		}

		/// <summary>
		/// Destroy all cached properties windows
		/// </summary>
		/// <returns></returns>
		public static void DestroyCachedWindows()
		{
			while (WindowCache?.TryTake(out var window) ?? false)
			{
				if (window is null)
					continue;

				window.Closed -= PropertiesWindow_Closed;
				window.Close();
			}
		}

		/// <summary>
		/// Returns task to wait for all properties windows to close
		/// </summary>
		/// <returns>Task to wait</returns>
		public static Task WaitClosingAll() => PropertiesWindowsClosingTCS?.Task ?? Task.CompletedTask;
	}
}
