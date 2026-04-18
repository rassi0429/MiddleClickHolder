using UnityEngine;
using UnityEditor;
using UnityEngine.UIElements;
using UnityEditor.UIElements;
using System.Collections.Generic;
using System.Runtime.InteropServices;

[InitializeOnLoad]
public static class ReferencePicker
{
    private static Object pickedObject;
    private static PickerOverlay overlay;

    public static Object PickedObject => pickedObject;
    public static bool HasPicked => pickedObject != null;

#region Win32 API
[System.Serializable]
public struct POINT
{
    public int X;
    public int Y;
}

[DllImport("user32.dll")]
private static extern bool GetCursorPos(out POINT lpPoint);

public static Vector2 GetGlobalCursorPos()
{
    if (GetCursorPos(out POINT p))
    {
        float scale = EditorGUIUtility.pixelsPerPoint;
        if (scale <= 0f) scale = 1f;
        return new Vector2(p.X / scale, p.Y / scale);
    }
    return Vector2.zero;
}
#endregion
    static ReferencePicker()
    {
        EditorApplication.projectWindowItemOnGUI += OnProjectItemGUI;
        EditorApplication.hierarchyWindowItemOnGUI += OnHierarchyItemGUI;
        EditorApplication.contextualPropertyMenu += OnContextualPropertyMenu;
        EditorApplication.update += OnUpdate;
    }

    private static void OnProjectItemGUI(string guid, Rect selectionRect)
    {
        var e = Event.current;
        if (e.type == EventType.MouseDown && e.button == 2 && selectionRect.Contains(e.mousePosition))
        {
            var path = AssetDatabase.GUIDToAssetPath(guid);
            var obj = AssetDatabase.LoadAssetAtPath<Object>(path);
            if (obj != null)
            {
                Pick(obj);
                e.Use();
            }
        }
    }

    private static void OnHierarchyItemGUI(int instanceID, Rect selectionRect)
    {
        var e = Event.current;
        if (e.type == EventType.MouseDown && e.button == 2 && selectionRect.Contains(e.mousePosition))
        {
            var obj = EditorUtility.InstanceIDToObject(instanceID);
            if (obj != null)
            {
                Pick(obj);
                e.Use();
            }
        }
    }

    private static void OnContextualPropertyMenu(GenericMenu menu, SerializedProperty property)
    {
        if (property.propertyType != SerializedPropertyType.ObjectReference) return;
        if (pickedObject == null) return;

        var propCopy = property.Copy();
        var picked = pickedObject;

        if (ReferencePickerInspectorHook.PendingMiddleClick)
        {
            propCopy.objectReferenceValue = picked;
            propCopy.serializedObject.ApplyModifiedProperties();
            NotifyDropConsumed();
            return;
        }

        menu.AddItem(new GUIContent($"Paste Picked: {picked.name}"), false, () =>
        {
            propCopy.objectReferenceValue = picked;
            propCopy.serializedObject.ApplyModifiedProperties();
            NotifyDropConsumed();
        });
    }

    private static void Pick(Object obj)
    {
        pickedObject = obj;
        ShowOverlay();
        Debug.Log($"[ReferencePicker] Picked: {obj.name}");
    }

    [MenuItem("Tools/Reference Picker/Clear %&m")]
    private static void ClearPick()
    {
        pickedObject = null;
        HideOverlay();
    }

    public static void NotifyDropConsumed()
    {
        pickedObject = null;
        HideOverlay();
    }

    private static void OnUpdate()
    {
        if (pickedObject != null && overlay != null)
        {
            overlay.FollowMouse();
        }
    }

    private static void ShowOverlay()
    {
        if (overlay == null)
        {
            overlay = ScriptableObject.CreateInstance<PickerOverlay>();
        }
        overlay.SetTarget(pickedObject);
        overlay.ShowOverlay();
    }

    private static void HideOverlay()
    {
        if (overlay != null)
        {
            overlay.Close();
            overlay = null;
        }
    }
}

public class PickerOverlay : EditorWindow
{
    private Object target;
    private GUIContent content;
    private static readonly Vector2 Size = new Vector2(220, 24);
    private static readonly Vector2 Offset = new Vector2(16, 8);

    public void SetTarget(Object obj)
    {
        target = obj;
        var icon = AssetPreview.GetMiniThumbnail(obj);
        content = new GUIContent(" " + obj.name, icon);
    }

    public void ShowOverlay()
    {
        FollowMouse();
        ShowPopup();
    }

    public void FollowMouse()
    {
        var mouse = ReferencePicker.GetGlobalCursorPos();
        position = new Rect(mouse.x + Offset.x, mouse.y + Offset.y, Size.x, Size.y);
        Repaint();
    }

    private void OnGUI()
    {
        if (target == null) { Close(); return; }

        var style = new GUIStyle(EditorStyles.helpBox)
        {
            alignment = TextAnchor.MiddleLeft,
            fontSize = 11,
            padding = new RectOffset(6, 6, 2, 2)
        };
        GUI.Label(new Rect(0, 0, position.width, position.height), content, style);

        var e = Event.current;
        if (e.type == EventType.MouseDown && e.button == 1)
        {
            ReferencePicker.NotifyDropConsumed();
            e.Use();
        }
    }
}

[InitializeOnLoad]
public static class ReferencePickerInspectorHook
{
    private static readonly Dictionary<IMGUIContainer, System.Action> wrappedHandlers = new Dictionary<IMGUIContainer, System.Action>();
    private static double nextCheck;

    internal static bool PendingMiddleClick;

    static ReferencePickerInspectorHook()
    {
        EditorApplication.update += OnUpdate;
    }

    private static void OnUpdate()
    {
        var now = EditorApplication.timeSinceStartup;
        if (now < nextCheck) return;
        nextCheck = now + 0.5;

        var inspectorType = typeof(Editor).Assembly.GetType("UnityEditor.InspectorWindow");
        if (inspectorType == null) return;

        foreach (var obj in Resources.FindObjectsOfTypeAll(inspectorType))
        {
            var w = obj as EditorWindow;
            if (w == null || w.rootVisualElement == null) continue;

            var containers = w.rootVisualElement.Query<IMGUIContainer>().ToList();
            foreach (var c in containers)
            {
                WrapIMGUI(c);
            }
        }

        var stale = new List<IMGUIContainer>();
        foreach (var k in wrappedHandlers.Keys) if (k == null) stale.Add(k);
        foreach (var k in stale) wrappedHandlers.Remove(k);
    }

    private static void WrapIMGUI(IMGUIContainer c)
    {
        if (c.onGUIHandler == null) return;
        if (wrappedHandlers.TryGetValue(c, out var mine) && ReferenceEquals(c.onGUIHandler, mine)) return;

        var original = c.onGUIHandler;
        System.Action wrapped = null;
        wrapped = () =>
        {
            var e = Event.current;
            if (e != null && e.type == EventType.MouseDown && e.button == 2 && ReferencePicker.HasPicked)
            {
                var picked = ReferencePicker.PickedObject;
                Debug.Log($"[Wrap] MiddleDown pos={e.mousePosition} picked={picked.name}");

                DragAndDrop.PrepareStartDrag();
                DragAndDrop.objectReferences = new Object[] { picked };
                DragAndDrop.visualMode = DragAndDropVisualMode.Link;

                var savedPos = e.mousePosition;
                var originalType = e.type;

                e.type = EventType.DragPerform;
                e.mousePosition = savedPos;
                try { original(); } catch (System.Exception ex) { Debug.LogError($"[Wrap] DragPerform ex: {ex.Message}"); }

                bool consumed = e.type == EventType.Used;
                Debug.Log($"[Wrap] DragPerform consumed={consumed}");
                e.type = originalType;

                if (consumed)
                {
                    ReferencePicker.NotifyDropConsumed();
                    UnityEditorInternal.InternalEditorUtility.RepaintAllViews();
                    nextCheck = 0;
                }
                return;
            }
            original();
        };
        c.onGUIHandler = wrapped;
        wrappedHandlers[c] = wrapped;
    }
}