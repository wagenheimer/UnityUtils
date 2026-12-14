using System;
using System.Collections.Generic;
using System.Linq;
using UnityEditor;
using UnityEngine;
using UnityEngine.Rendering;

namespace Wagenheimer.UnityUtils.Editor
{
    /// <summary>
    /// Cria (ou reaproveita) um tier de qualidade "Mobile" com o proprio Render Pipeline Asset.
    ///
    /// Por que existe: o erro mais comum em jogo que roda em PC e celular e' o celular pagar o
    /// mesmo asset de pipeline do PC - HDR ligado, MSAA, render scale 1.0, mais luzes por objeto.
    /// Um segundo asset, mais barato, e' o que a Unity recomenda (um URP asset por tier).
    ///
    /// O helper duplica o pipeline atual como "*_Mobile", desliga HDR e MSAA, baixa o render scale,
    /// cria o nivel "Mobile" no QualitySettings e aponta Android/iPhone/tvOS para ele. E'
    /// idempotente: rodar de novo so' reaplica os valores.
    ///
    /// ATENCAO: nao mexe em Depth/Opaque Texture. Se algum shader do projeto amostra
    /// _CameraDepthTexture ou _CameraOpaqueTexture, desligar deixa o efeito preto/invisivel.
    /// Procure antes: _CameraDepthTexture, _CameraOpaqueTexture, SampleSceneDepth, SampleSceneColor.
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

        /// <summary>Idempotente: garante o asset, o nivel de qualidade e o vinculo por plataforma.</summary>
        public static string Build()
        {
            var current = GraphicsSettings.defaultRenderPipeline;
            if (current == null)
            {
                return "ABORTADO: nao ha Render Pipeline Asset em Project Settings > Graphics. " +
                       "Configure o Scriptable Render Pipeline Settings antes.";
            }

            var sourcePath = AssetDatabase.GetAssetPath(current);
            if (string.IsNullOrEmpty(sourcePath))
                return $"ABORTADO: o pipeline atual ({current.name}) nao e' um asset do projeto.";

            var folder = System.IO.Path.GetDirectoryName(sourcePath)?.Replace('\\', '/') ?? "Assets";
            var baseName = System.IO.Path.GetFileNameWithoutExtension(sourcePath);
            var mobilePath = $"{folder}/{baseName}{MobileSuffix}.asset";

            if (AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(mobilePath) == null)
            {
                if (!AssetDatabase.CopyAsset(sourcePath, mobilePath))
                    return "ABORTADO: CopyAsset falhou para " + mobilePath;
            }

            var mobile = AssetDatabase.LoadAssetAtPath<RenderPipelineAsset>(mobilePath);
            if (mobile == null) return "ABORTADO: nao consegui carregar " + mobilePath;

            var changes = new List<string>();
            var pipelineSettings = new SerializedObject(mobile);

            Apply(pipelineSettings, "m_SupportsHDR", p => p.boolValue = false, "HDR off", changes);

            // No URP o campo guarda o NUMERO DE AMOSTRAS: 1 = Disabled, 2 = 2x, 4 = 4x, 8 = 8x.
            // Escrever 0 gera "Requested MSAA samples count (0) is not viable. Changing to (1)"
            // a cada render de camera (medido: 72.683 vezes em uma sessao).
            Apply(pipelineSettings, "m_MSAA", p => p.intValue = 1, "MSAA off (1 = Disabled)", changes);

            Apply(pipelineSettings, "m_RenderScale", p => p.floatValue = MobileRenderScale,
                $"renderScale {MobileRenderScale}", changes);

            pipelineSettings.ApplyModifiedPropertiesWithoutUndo();
            EditorUtility.SetDirty(mobile);

            var qualityIndex = EnsureQualityLevel(mobilePath);

            AssetDatabase.SaveAssets();
            AssetDatabase.Refresh();

            return $"pipeline={mobilePath}, nivel='{MobileQualityName}' indice={qualityIndex}, " +
                   $"mudancas=[{string.Join(", ", changes)}]";
        }

        /// <summary>Aplica o ajuste quando a propriedade existe (o asset pode nao ser URP).</summary>
        private static void Apply(SerializedObject settings, string propertyName,
            Action<SerializedProperty> set, string description, List<string> changes)
        {
            var property = settings.FindProperty(propertyName);
            if (property == null) return;

            set(property);
            changes.Add(description);
        }

        private static int EnsureQualityLevel(string mobilePipelinePath)
        {
            var qualityAsset = AssetDatabase
                .LoadAllAssetsAtPath("ProjectSettings/QualitySettings.asset")
                .FirstOrDefault();

            if (qualityAsset == null)
                throw new InvalidOperationException("QualitySettings.asset nao encontrado.");

            var settings = new SerializedObject(qualityAsset);
            var levels = settings.FindProperty("m_QualitySettings");
            if (levels == null || levels.arraySize == 0)
                throw new InvalidOperationException("m_QualitySettings vazio.");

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
                var template = levels.GetArrayElementAtIndex(0);
                levels.arraySize += 1;
                index = levels.arraySize - 1;
                CopyVisibleInto(template, levels.GetArrayElementAtIndex(index));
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

            // Celular passa a usar o tier novo por padrao.
            foreach (var platform in MobilePlatformKeys)
            {
                var platformProperty = settings.FindProperty("m_PerPlatformDefaultQuality." + platform);
                if (platformProperty != null) platformProperty.intValue = index;
            }

            settings.ApplyModifiedPropertiesWithoutUndo();
            AssetDatabase.SaveAssets();
            return index;
        }

        /// <summary>Copia os filhos diretos de um elemento de array (escalares e referencias).</summary>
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
