using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Creates (or reuses) a "Mobile" quality tier with its own Render Pipeline Asset.
    ///
    /// Why it exists: the most common mistake in a game that ships on PC and mobile is the phone
    /// paying for the same pipeline asset as the PC - HDR on, MSAA, render scale 1.0, more lights
    /// per object. A second, cheaper asset is what Unity recommends (one URP asset per tier).
    ///
    /// The helper duplicates the current pipeline as "*_Mobile", turns HDR and MSAA off, lowers
    /// the render scale, creates the "Mobile" level in QualitySettings and points Android/iPhone/tvOS
    /// to it. It is idempotent: running it again only re-applies the values.
    ///
    /// NOTE: it does not touch Depth/Opaque Texture. If a project shader samples
    /// _CameraDepthTexture or _CameraOpaqueTexture, turning them off makes the effect black/invisible.
    /// Search first: _CameraDepthTexture, _CameraOpaqueTexture, SampleSceneDepth, SampleSceneColor.
    ///
    /// Menu: Tools > Wagenheimer > Unity Utils > Optimization > Create Mobile URP Tier
    /// CLI:  unity command script eval --code "return MobileUrpTierBuilder.Build();"
    /// </summary>
    public static class MobileUrpTierBuilder
    {
        private const string MenuPath = "Tools/Wagenheimer/Unity Utils/Optimization/Create Mobile URP Tier";
        private const string MobileSuffix = "_Mobile";
        private const string MobileQualityName = "Mobile";
        private const float MobileRenderScale = 0.85f;

        private static readonly string[] MobilePlatformKeys = { "Android", "iPhone", "tvOS" };

        [MenuItem(MenuPath)]
        private static void BuildFromMenu() => Debug.Log("[MobileUrpTier] " + Build());

        /// <summary>Idempotent: guarantees the asset, the quality level and the per-platform binding.</summary>
        public static string Build()
        {
            var current = GraphicsSettings.defaultRenderPipeline;
            if (current == null)
            {
                return "ABORTED: there is no Render Pipeline Asset in Project Settings > Graphics. " +
                       "Configure the Scriptable Render Pipeline Settings first.";
            }

            var sourcePath = AssetDatabase.GetAssetPath(current);
            if (string.IsNullOrEmpty(sourcePath))
                return $"ABORTED: the current pipeline ({current.name}) is not an asset in the project.";

            var folder = System.IO.Path.GetDirectoryName(sourcePath)?.Replace('\\', '/') ?? "Assets";
            var baseName = System.IO.Path.GetFileNameWithoutExtension(sourcePath);
            var mobilePath = $"{folder}/{baseName}{MobileSuffix}.asset";

            if (AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(mobilePath) == null)
            {
                if (!AssetDatabase.CopyAsset(sourcePath, mobilePath))
                    return "ABORTED: CopyAsset failed for " + mobilePath;
            }

            var mobile = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(mobilePath);
            if (mobile == null) return "ABORTED: could not load " + mobilePath;

            var changes = new List<string>();
            var pipelineSettings = new SerializedObject(mobile);

            Apply(pipelineSettings, "m_SupportsHDR", p =>
            {
                if (!p.boolValue) return false;
                p.boolValue = false;
                return true;
            }, "HDR off", changes);

            // In URP the field stores the SAMPLE COUNT: 1 = Disabled, 2 = 2x, 4 = 4x, 8 = 8x.
            // Writing 0 logs "Requested MSAA samples count (0) is not viable. Changing to (1)"
            // on every camera render (measured: 72,683 times in one session).
            Apply(pipelineSettings, "m_MSAA", p =>
            {
                if (p.intValue == 1) return false;
                p.intValue = 1;
                return true;
            }, "MSAA off (1 = Disabled)", changes);

            Apply(pipelineSettings, "m_RenderScale", p =>
            {
                if (Mathf.Approximately(p.floatValue, MobileRenderScale)) return false;
                p.floatValue = MobileRenderScale;
                return true;
            }, $"renderScale {MobileRenderScale}", changes);

            if (changes.Count > 0)
            {
                pipelineSettings.ApplyModifiedPropertiesWithoutUndo();
                EditorUtility.SetDirty(mobile);
            }

            var qualityIndex = EnsureQualityLevel(mobilePath);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            return $"pipeline={mobilePath}, level='{MobileQualityName}' index={qualityIndex}, " +
                   $"changes=[{string.Join(", ", changes)}]";
        }

        /// <summary>Applies the change when the property exists (the asset may not be URP); records only real changes.</summary>
        private static void Apply(SerializedObject settings, string propertyName,
            Func<SerializedProperty, bool> set, string description, List<string> changes)
        {
            var property = settings.FindProperty(propertyName);
            if (property == null) return;

            if (set(property)) changes.Add(description);
        }

        private static int EnsureQualityLevel(string mobilePipelinePath)
        {
            var qualityAsset = AssetDatabase
                .LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset")
                .FirstOrDefault();

            if (qualityAsset == null)
                throw new InvalidOperationException("QualitySettings.asset not found.");

            var settings = new SerializedObject(qualityAsset);
            var levels = settings.FindProperty("m_QualitySettings");
            if (levels == null || levels.arraySize == 0)
                throw new InvalidOperationException("m_QualitySettings is empty.");

            var index = -1;
            for (var i = 0; i < levels.arraySize; i++)
            {
                var existing = levels.GetArrayElementAtIndex(i).FindPropertyRelative("name");
                if (existing != null && existing.stringValue == MobileQualityName)
                {
                    index = i;
                    break;
                }
            }

            if (index < 0)
            {
                var templateIndex = 0;
                levels.arraySize += 1;
                index = levels.arraySize - 1;
                // Re-fetch both elements after resizing: a SerializedProperty captured before the resize
                // can be stale.
                CopyVisibleInto(levels.GetArrayElementAtIndex(templateIndex), levels.GetArrayElementAtIndex(index));
            }

            var level = levels.GetArrayElementAtIndex(index);

            var nameProperty = level.FindPropertyRelative("name");
            if (nameProperty != null) nameProperty.stringValue = MobileQualityName;

            var pipelineProperty = level.FindPropertyRelative("customRenderPipeline");
            if (pipelineProperty != null)
            {
                pipelineProperty.objectReferenceValue =
                    AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(mobilePipelinePath);
            }

            // Mobile platforms now default to the new tier.
            foreach (var platform in MobilePlatformKeys)
            {
                var platformProperty = settings.FindProperty("m_PerPlatformDefaultQuality." + platform);
                if (platformProperty != null) platformProperty.intValue = index;
            }

            settings.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            return index;
        }

        /// <summary>Copies the direct children of an array element (scalars and references).</summary>
        private static void CopyVisibleInto(SerializedProperty source, SerializedProperty destination)
        {
            var cursor = source.Copy();
            var end = cursor.GetEndProperty();
            var enterChildren = true;

            while (cursor.NextVisible(enterChildren) && !SerializedProperty.EqualContents(cursor, end))
            {
                enterChildren = false;

                var relative = cursor.propertyPath.Substring(source.propertyPath.Length + 1);
                var target = destination.FindPropertyRelative(relative);
                if (target == null || target.propertyType != cursor.propertyType) continue;

                switch (cursor.propertyType)
                {
                    case SerializedPropertyType.Integer: target.intValue = cursor.intValue; break;
                    case SerializedPropertyType.Boolean: target.boolValue = cursor.boolValue; break;
                    case SerializedPropertyType.Float: target.floatValue = cursor.floatValue; break;
                    case SerializedPropertyType.String: target.stringValue = cursor.stringValue; break;
                    case SerializedPropertyType.Enum: target.enumValueIndex = cursor.enumValueIndex; break;
                    case SerializedPropertyType.Color: target.colorValue = cursor.colorValue; break;
                    case SerializedPropertyType.Vector2: target.vector2Value = cursor.vector2Value; break;
                    case SerializedPropertyType.Vector3: target.vector3Value = cursor.vector3Value; break;
                    case SerializedPropertyType.Vector4: target.vector4Value = cursor.vector4Value; break;
                    case SerializedPropertyType.ObjectReference:
                        target.objectReferenceValue = cursor.objectReferenceValue;
                        break;
                }
            }
        }
    }
}
