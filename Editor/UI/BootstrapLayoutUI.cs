using System;
using System.Linq;
using UnityEditor;
using UnityEngine.UIElements;

namespace Wagenheimer.UnityUtils.Editor
{
    internal static partial class BootstrapUI
    {
        /// <summary>The bootstrap hierarchy as a ✓/✗ list, with the one-click fix when something is nested.</summary>
        public static VisualElement BuildSceneLayout(BootstrapStatus status, Action afterFix)
        {
            var box = new VisualElement();
            if (status?.SceneExists != true)
            {
                box.Add(new Label("No bootstrap scene yet."));
                return box;
            }

            var rows = BootstrapPersistenceChecks.DescribeLayout(status.ScenePath);
            foreach (var r in rows)
            {
                var row = Row();
                row.style.marginLeft = r.IsChild ? 24 : 0;
                var mark = new Label(r.Ok ? "✓" : "✗");
                mark.style.width = 16;
                mark.style.color = r.Ok ? Ok : Bad;
                row.Add(mark);
                row.Add(new Label(r.Name));
                row.Add(Chip(r.Role, Neutral));
                row.Add(Chip(r.Verdict, r.Ok ? Ok : Bad));
                box.Add(row);
            }

            if (rows.Any(r => r.IsChild && !r.Ok))
                box.Add(SmallButton("Move to Root", () =>
                {
                    if (!EditorUtility.DisplayDialog("Move to Root",
                            "Move the nested objects to the root of the bootstrap scene? Objects that come from a prefab are " +
                            "saved as their own prefab and removed from the parent prefab.", "Move", "Cancel")) return;
                    BootstrapPersistenceChecks.MoveSelfPersistingToRoot(status.ScenePath);
                    afterFix?.Invoke();
                }));

            return box;
        }
    }
}
