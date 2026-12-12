using System;
using System.IO;
using System.Xml;
using UnityEditor;
using UnityEditor.Android;
using UnityEditor.Build;
using UnityEngine;

namespace Outernet
{
    public sealed class AndroidManifestPostProcess : IPostGenerateGradleAndroidProject
    {
        private const string AndroidNamespace = "http://schemas.android.com/apk/res/android";
        private const string GameActivityLauncher = "com.unity3d.player.UnityPlayerGameActivity";
        private const string ActivityLauncher = "com.unity3d.player.UnityPlayerActivity";
        private const string ImmersiveHmdCategory = "org.khronos.openxr.intent.category.IMMERSIVE_HMD";
        private const string GameActivityTheme = "@style/Theme.AppCompat.NoActionBar";
        private const string CleartextTrafficVariable = "ALLOW_CLEARTEXT_TRAFFIC";

        public int callbackOrder => 0;

        public void OnPostGenerateGradleAndroidProject(string path)
        {
            bool allowCleartext = ReadCleartextFlag();
            string manifestPath = Path.Combine(path, "src", "main", "AndroidManifest.xml");
            XmlDocument document = new();
            document.Load(manifestPath);
            bool changed = RewriteLauncherActivity(document);

            if (allowCleartext)
            {
                changed |= AllowCleartextTraffic(document, manifestPath);
            }

            if (changed)
            {
                document.Save(manifestPath);
            }
        }

        private static bool ReadCleartextFlag()
        {
            string value = Environment.GetEnvironmentVariable(CleartextTrafficVariable);
            if (value != null && value != "true" && value != "false")
            {
                throw new BuildFailedException($"{CleartextTrafficVariable} must be 'true' or 'false' — got '{value}'");
            }

            return value == "true";
        }

        private static bool RewriteLauncherActivity(XmlDocument document)
        {
            // Leave the launcher unchanged when no platform is applied
            Platform platform;
            try
            {
                platform = PlatformCatalog.Find(PlayerBuild.ReadPlatformRecord().Platform);
            }
            catch (BuildFailedException)
            {
                return false;
            }

            var namespaceManager = new XmlNamespaceManager(document.NameTable);
            namespaceManager.AddNamespace("android", AndroidNamespace);
            var launcherActivity = document.SelectSingleNode(
                "/manifest/application/activity[intent-filter/category[@android:name='android.intent.category.LAUNCHER']]",
                namespaceManager
            );
            if (launcherActivity is not XmlElement activity)
                return false;

            bool gameActivity = platform.ApplicationEntry == AndroidApplicationEntry.GameActivity;
            string launcher = gameActivity ? GameActivityLauncher : ActivityLauncher;
            bool changed = false;

            if (activity.GetAttribute("name", AndroidNamespace) != launcher)
            {
                activity.SetAttribute("name", AndroidNamespace, launcher);
                changed = true;
            }

            // Unity disables the legacy activity under the GameActivity entry point, so the rename alone ships a dead launcher
            if (gameActivity && activity.GetAttribute("enabled", AndroidNamespace) != "true")
            {
                activity.SetAttribute("enabled", AndroidNamespace, "true");
                changed = true;
            }

            // GameActivity extends AppCompatActivity, which rejects the UnityPlayerActivity theme at launch
            if (gameActivity && activity.GetAttribute("theme", AndroidNamespace) != GameActivityTheme)
            {
                activity.SetAttribute("theme", AndroidNamespace, GameActivityTheme);
                changed = true;
            }

            if (platform.AndroidLauncherImmersiveHmd)
            {
                changed |= AppendImmersiveHmdCategory(activity, namespaceManager);
            }

            if (changed)
            {
                Debug.Log($"[playerbuild] launcher activity normalized to '{launcher}' for '{platform.Name}'");
            }

            return changed;
        }

        private static bool AllowCleartextTraffic(XmlDocument document, string manifestPath)
        {
            // Android blocks plain HTTP by default from API 28 on; ALLOW_CLEARTEXT_TRAFFIC is the build-time opt-in
            if (document.SelectSingleNode("/manifest/application") is not XmlElement application)
            {
                throw new BuildFailedException($"No <application> element in {manifestPath}");
            }

            if (application.GetAttribute("usesCleartextTraffic", AndroidNamespace) == "true")
            {
                return false;
            }

            application.SetAttribute("usesCleartextTraffic", AndroidNamespace, "true");
            Debug.Log($"[playerbuild] cleartext traffic allowed via {CleartextTrafficVariable}");
            return true;
        }

        private static bool AppendImmersiveHmdCategory(XmlElement activity, XmlNamespaceManager namespaceManager)
        {
            var intentFilter = activity.SelectSingleNode(
                "intent-filter[category[@android:name='android.intent.category.LAUNCHER']]",
                namespaceManager
            );
            if (intentFilter is not XmlElement filter)
                return false;

            // The Android XR home lists an OpenXR app only when its launcher carries the IMMERSIVE_HMD category
            if (
                filter.SelectSingleNode("category[@android:name='" + ImmersiveHmdCategory + "']", namespaceManager)
                != null
            )
                return false;

            var category = filter.OwnerDocument.CreateElement("category");
            category.SetAttribute("name", AndroidNamespace, ImmersiveHmdCategory);
            filter.AppendChild(category);
            return true;
        }
    }
}
