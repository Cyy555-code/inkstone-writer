using Android.App;
using Android.Content.PM;
using Android.OS;

namespace Inkstone.Mobile;

[Activity(Theme = "@style/Maui.SplashTheme", MainLauncher = true, LaunchMode = LaunchMode.SingleTop, ConfigurationChanges = ConfigChanges.ScreenSize | ConfigChanges.Orientation | ConfigChanges.UiMode | ConfigChanges.ScreenLayout | ConfigChanges.SmallestScreenSize | ConfigChanges.Density)]
public class MainActivity : MauiAppCompatActivity
{
	protected override void OnCreate(Bundle? savedInstanceState)
	{
		base.OnCreate(savedInstanceState);
		Window?.SetBackgroundDrawable(
			new Android.Graphics.Drawables.ColorDrawable(
				Android.Graphics.Color.ParseColor("#F2F4F3")));
	}
}
