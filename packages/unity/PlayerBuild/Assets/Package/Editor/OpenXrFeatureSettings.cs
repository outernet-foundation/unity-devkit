using System;
using System.Collections.Generic;
using System.Globalization;
using System.Linq;
using System.Reflection;
using UnityEditor.Build;
using UnityEngine;
using UnityEngine.XR.OpenXR;
using UnityEngine.XR.OpenXR.Features;

namespace Outernet
{
    public static class OpenXrFeatureSettings
    {
        public static void Apply(Platform platform)
        {
            OpenXRFeature[] features = OpenXRSettings
                .GetSettingsForBuildTargetGroup(platform.TargetGroup)
                .GetFeatures();
            foreach (OpenXrFeatureSetting setting in platform.OpenXrFeatureSettings)
            {
                OpenXRFeature feature = FindFeature(features, setting.Feature);
                PropertyInfo property = FindProperty(feature, setting);
                property.SetValue(feature, ConvertValue(setting, property.PropertyType));
            }

            Debug.Log($"[playerbuild] OpenXR feature settings applied: {Describe(platform)}");
        }

        public static void Verify(Platform platform, List<string> mismatches)
        {
            OpenXRFeature[] features = OpenXRSettings
                .GetSettingsForBuildTargetGroup(platform.TargetGroup)
                .GetFeatures();
            foreach (OpenXrFeatureSetting setting in platform.OpenXrFeatureSettings)
            {
                OpenXRFeature feature = features.FirstOrDefault(candidate =>
                    candidate.GetType().FullName == setting.Feature
                );
                if (feature == null)
                {
                    mismatches.Add($"OpenXR feature '{setting.Feature}' named by a feature setting is not present");
                    continue;
                }

                PropertyInfo property = feature
                    .GetType()
                    .GetProperty(setting.Property, BindingFlags.Public | BindingFlags.Instance);
                if (property == null)
                {
                    mismatches.Add($"OpenXR feature '{setting.Feature}' has no public '{setting.Property}' property");
                    continue;
                }

                object expected = ConvertValue(setting, property.PropertyType);
                object effective = property.GetValue(feature);
                if (!Equals(expected, effective))
                {
                    mismatches.Add(
                        $"OpenXR feature setting {setting.Feature}.{setting.Property}: expected '{Text(expected)}',"
                            + $" effective '{Text(effective)}'"
                    );
                }
            }
        }

        private static OpenXRFeature FindFeature(OpenXRFeature[] features, string featureFullName)
        {
            return features.FirstOrDefault(candidate => candidate.GetType().FullName == featureFullName)
                ?? throw new BuildFailedException(
                    $"OpenXR feature '{featureFullName}' named by a platform feature setting is not present —"
                        + " install the package that provides it"
                );
        }

        private static PropertyInfo FindProperty(OpenXRFeature feature, OpenXrFeatureSetting setting)
        {
            return feature.GetType().GetProperty(setting.Property, BindingFlags.Public | BindingFlags.Instance)
                ?? throw new BuildFailedException(
                    $"OpenXR feature '{setting.Feature}' has no public '{setting.Property}' property"
                );
        }

        private static object ConvertValue(OpenXrFeatureSetting setting, Type propertyType)
        {
            try
            {
                if (propertyType == typeof(string))
                {
                    return setting.Value;
                }

                if (propertyType.IsEnum)
                {
                    return Enum.Parse(propertyType, setting.Value, true);
                }

                return Convert.ChangeType(setting.Value, propertyType, CultureInfo.InvariantCulture);
            }
            catch (ArgumentException error)
            {
                throw new BuildFailedException(ConvertErrorMessage(setting, propertyType, error));
            }
            catch (FormatException error)
            {
                throw new BuildFailedException(ConvertErrorMessage(setting, propertyType, error));
            }
            catch (InvalidCastException error)
            {
                throw new BuildFailedException(ConvertErrorMessage(setting, propertyType, error));
            }
        }

        private static string Describe(Platform platform)
        {
            return string.Join(
                ", ",
                platform.OpenXrFeatureSettings.Select(setting =>
                    $"{setting.Feature}.{setting.Property}={setting.Value}"
                )
            );
        }

        private static string ConvertErrorMessage(OpenXrFeatureSetting setting, Type propertyType, Exception error)
        {
            return $"OpenXR feature setting {setting.Feature}.{setting.Property} value '{setting.Value}'"
                + $" does not convert to {propertyType.Name}: {error.Message}";
        }

        private static string Text(object value)
        {
            return Convert.ToString(value, CultureInfo.InvariantCulture) ?? "";
        }
    }
}
