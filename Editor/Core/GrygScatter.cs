using System.Collections.Generic;
using UnityEditor;
using UnityEditorInternal;
using UnityEngine;

public class GrygScatter : EditorWindow
{
	private enum SourceMode
	{
		Selection,
		Prefab
	}

	private enum AreaMode
	{
		Radius,
		Volume
	}

	private enum RadiusAxes
	{
		XZ,
		XY,
		YZ,
		XYZ
	}

	private enum CenterMode
	{
		SelectionAverage,
		TransformAnchor,
		CustomPoint
	}

	private enum PrefabCenterMode
	{
		TransformAnchor,
		CustomPoint
	}

	private const string k_PrefPrefix = "GoScatter_";
	private const int k_MaxPlacementAttempts = 40;
	private const int k_MaxLiftPasses = 8;
	private const float k_PreviewLineWidth = 3.5f;
	private const int k_CircleSegments = 64;

	private SourceMode m_SourceMode = SourceMode.Selection;
	private GameObject m_Prefab = null;
	private int m_SpawnCount = 10;
	private Transform m_SpawnParent = null;

	private CenterMode m_CenterMode = CenterMode.SelectionAverage;
	private Transform m_AnchorTransform = null;
	private Vector3 m_CustomCenter = Vector3.zero;

	private AreaMode m_AreaMode = AreaMode.Radius;
	private RadiusAxes m_RadiusAxes = RadiusAxes.XZ;
	private float m_Radius = 5f;
	private Vector3 m_VolumeSize = new Vector3(10f, 10f, 10f);
	private float m_MinSpacing = 0f;

	private bool m_RandomScatter = false;
	private bool m_IncludeInactive = false;
	private bool m_MoveAboveCollisions = false;
	private float m_SurfaceOffset = 0f;
	private LayerMask m_CollisionMask = ~0;

	private bool m_ShowPreviewAppearance = false;
	private Color m_PreviewColor = new Color(0.15f, 0.9f, 1f, 1f);
	private float m_PreviewOpacity = 0.12f;

	private readonly Dictionary<Transform, Vector3> m_OriginalPositions = new Dictionary<Transform, Vector3>();
	private readonly List<Transform> m_SpawnedPreviewObjects = new List<Transform>();
	private Vector3 m_CachedCenter;
	private bool m_HasPendingPreview = false;
	private bool m_PendingIsPrefabSpawn = false;

	[MenuItem("GameObject/GrygTools/Scatter", false, 10)]
	[MenuItem("GrygTools/Scatter")]
	public static void ShowWindow()
	{
		GrygScatter window = GetWindow<GrygScatter>("GoScatter");
		window.minSize = new Vector2(310f, 430f);
	}

	private void OnEnable()
	{
		LoadPrefs();
		EnforceValidCenterModeForSource();
		SceneView.duringSceneGui += OnSceneGUI;
		SceneView.RepaintAll();
	}

	private void OnDisable()
	{
		SceneView.duringSceneGui -= OnSceneGUI;
		SceneView.RepaintAll();
	}

	private void OnGUI()
	{
		EditorGUI.BeginChangeCheck();

		GUILayout.Label("Source Setup", EditorStyles.boldLabel);
		EditorGUILayout.Space(2);

		// Lock SourceMode while a preview is active so Selection vs Prefab states don't mix
		using (new EditorGUI.DisabledScope(m_HasPendingPreview))
		{
			SourceMode previousSourceMode = m_SourceMode;
			m_SourceMode = (SourceMode)EditorGUILayout.EnumPopup("Source Mode", m_SourceMode);

			if (m_SourceMode != previousSourceMode)
			{
				EnforceValidCenterModeForSource();
			}
		}

		if (m_SourceMode == SourceMode.Prefab)
		{
			EditorGUI.indentLevel++;

			using (new EditorGUI.DisabledScope(m_HasPendingPreview))
			{
				m_Prefab = (GameObject)EditorGUILayout.ObjectField(
						"Prefab",
						m_Prefab,
						typeof(GameObject),
						false
					);
			}

			m_SpawnCount = Mathf.Max(1, EditorGUILayout.IntField("Spawn Count", m_SpawnCount));
			m_SpawnParent = (Transform)EditorGUILayout.ObjectField(
					"Parent (Optional)",
					m_SpawnParent,
					typeof(Transform),
					true
				);

			EditorGUI.indentLevel--;

			if (m_Prefab == null)
			{
				EditorGUILayout.HelpBox(
						"Assign a Prefab asset from the Project window to spawn copies.",
						UnityEditor.MessageType.Info
					);
			}
		}

		EditorGUILayout.Space(8);
		GUILayout.Label("Anchor Setup", EditorStyles.boldLabel);
		EditorGUILayout.Space(2);

		CenterMode previousCenterMode = m_CenterMode;

		if (m_SourceMode == SourceMode.Prefab)
		{
			// Restrict Center Mode in Prefab mode so SelectionAverage cannot be chosen
			PrefabCenterMode prefabCenter = m_CenterMode == CenterMode.TransformAnchor
				? PrefabCenterMode.TransformAnchor
				: PrefabCenterMode.CustomPoint;

			prefabCenter = (PrefabCenterMode)EditorGUILayout.EnumPopup("Center Mode", prefabCenter);
			m_CenterMode = prefabCenter == PrefabCenterMode.TransformAnchor
				? CenterMode.TransformAnchor
				: CenterMode.CustomPoint;
		}
		else
		{
			m_CenterMode = (CenterMode)EditorGUILayout.EnumPopup("Center Mode", m_CenterMode);
		}

		if (m_CenterMode == CenterMode.CustomPoint && previousCenterMode != CenterMode.CustomPoint)
		{
			List<Transform> selTargets = GetTopLevelTargets();
			if (selTargets.Count > 0)
			{
				m_CustomCenter = ComputeSelectionAverage(selTargets);
			}
		}

		if (m_CenterMode == CenterMode.TransformAnchor)
		{
			EditorGUI.indentLevel++;
			m_AnchorTransform = (Transform)EditorGUILayout.ObjectField(
					"Anchor Transform",
					m_AnchorTransform,
					typeof(Transform),
					true
				);
			EditorGUI.indentLevel--;

			if (m_AnchorTransform == null)
			{
				string fallbackMsg = m_SourceMode == SourceMode.Prefab
					? "Assign a Transform to act as the scatter center (or (0, 0, 0) will be used as fallback)."
					: "Assign a Transform to act as the scatter center (or Selection Average will be used as fallback).";

				EditorGUILayout.HelpBox(fallbackMsg, UnityEditor.MessageType.Warning);
			}
		}
		else if (m_CenterMode == CenterMode.CustomPoint)
		{
			EditorGUI.indentLevel++;
			m_CustomCenter = EditorGUILayout.Vector3Field("Center Point", m_CustomCenter);

			List<Transform> selTargets = GetTopLevelTargets();
			bool hasSelectionRef =
				selTargets.Count > 0 || (m_HasPendingPreview && !m_PendingIsPrefabSpawn && m_OriginalPositions.Count > 0);
			using (new EditorGUI.DisabledScope(!hasSelectionRef))
			{
				if (GUILayout.Button("Center on Selection"))
				{
					if (m_HasPendingPreview && !m_PendingIsPrefabSpawn && m_OriginalPositions.Count > 0)
					{
						Vector3 origAvg = Vector3.zero;
						int validCount = 0;
						foreach (KeyValuePair<Transform, Vector3> entry in m_OriginalPositions)
						{
							if (entry.Key != null)
							{
								origAvg += entry.Value;
								validCount++;
							}
						}
						if (validCount > 0)
						{
							m_CustomCenter = origAvg / validCount;
						}
					}
					else if (selTargets.Count > 0)
					{
						m_CustomCenter = ComputeSelectionAverage(selTargets);
					}
				}
			}
			EditorGUI.indentLevel--;
		}

		EditorGUILayout.Space(8);
		GUILayout.Label("Area Setup", EditorStyles.boldLabel);
		EditorGUILayout.Space(2);

		m_AreaMode = (AreaMode)EditorGUILayout.EnumPopup("Area Mode", m_AreaMode);

		if (m_AreaMode == AreaMode.Radius)
		{
			m_RadiusAxes = (RadiusAxes)EditorGUILayout.EnumPopup("Axes", m_RadiusAxes);
			m_Radius = Mathf.Max(0f, EditorGUILayout.FloatField("Radius", m_Radius));
		}
		else
		{
			float x = Mathf.Max(0f, EditorGUILayout.FloatField("Size X", m_VolumeSize.x));
			float y = Mathf.Max(0f, EditorGUILayout.FloatField("Size Y", m_VolumeSize.y));
			float z = Mathf.Max(0f, EditorGUILayout.FloatField("Size Z", m_VolumeSize.z));
			m_VolumeSize = new Vector3(x, y, z);
		}

		EditorGUILayout.Space(8);
		GUILayout.Label("Distribution Settings", EditorStyles.boldLabel);
		EditorGUILayout.Space(2);

		m_MinSpacing = Mathf.Max(0f, EditorGUILayout.FloatField("Min Spacing", m_MinSpacing));
		m_RandomScatter = EditorGUILayout.Toggle("Random Scatter", m_RandomScatter);

		if (m_SourceMode == SourceMode.Selection)
		{
			m_IncludeInactive = EditorGUILayout.Toggle("Include Inactive", m_IncludeInactive);
		}

		EditorGUILayout.Space(6);
		m_MoveAboveCollisions = EditorGUILayout.Toggle("Move Above Collisions", m_MoveAboveCollisions);
		if (m_MoveAboveCollisions)
		{
			EditorGUI.indentLevel++;
			m_SurfaceOffset = Mathf.Max(0f, EditorGUILayout.FloatField("Surface Offset", m_SurfaceOffset));

			int tempMask = EditorGUILayout.MaskField(
					"Collision Layers",
					InternalEditorUtility.LayerMaskToConcatenatedLayersMask(m_CollisionMask),
					InternalEditorUtility.layers
				);
			m_CollisionMask = InternalEditorUtility.ConcatenatedLayersMaskToLayerMask(tempMask);

			EditorGUI.indentLevel--;
		}
		EditorGUILayout.Space(8);
		m_ShowPreviewAppearance = EditorGUILayout.Foldout(
				m_ShowPreviewAppearance,
				"Preview Appearance",
				true,
				EditorStyles.foldoutHeader
			);
		if (m_ShowPreviewAppearance)
		{
			EditorGUI.indentLevel++;
			m_PreviewColor = EditorGUILayout.ColorField(new GUIContent("Preview Color"), m_PreviewColor, true, false, false);
			m_PreviewOpacity = EditorGUILayout.Slider("Fill Opacity", m_PreviewOpacity, 0f, 1f);
			EditorGUI.indentLevel--;
		}
		if (EditorGUI.EndChangeCheck())
		{
			SavePrefs();
			if (m_HasPendingPreview)
			{
				// Only update the volume; objects are re-scattered when Preview is clicked
				m_CachedCenter = ResolveCurrentCenter(GetTopLevelTargets());
			}
			SceneView.RepaintAll();
		}
		EditorGUILayout.Space(10);
		List<Transform> currentTargets = GetTopLevelTargets();
		if (!m_HasPendingPreview && m_SourceMode == SourceMode.Selection && currentTargets.Count == 0)
		{
			EditorGUILayout.HelpBox(
					"Select one or more GameObjects in the Hierarchy to preview distribution.",
					UnityEditor.MessageType.Info
				);
		}
		EditorGUILayout.BeginHorizontal();
		using (new EditorGUI.DisabledScope(!m_HasPendingPreview))
		{
			if (GUILayout.Button("Undo", GUILayout.Height(30)))
			{
				RevertPreview();
			}
		}
		bool canPreview = m_HasPendingPreview
			|| (m_SourceMode == SourceMode.Selection && currentTargets.Count > 0)
			|| (m_SourceMode == SourceMode.Prefab && m_Prefab != null);
		using (new EditorGUI.DisabledScope(!canPreview))
		{
			if (GUILayout.Button("Preview", GUILayout.Height(30)))
			{
				RunPreview(currentTargets);
			}
		}
		using (new EditorGUI.DisabledScope(!m_HasPendingPreview))
		{
			if (GUILayout.Button("Apply", GUILayout.Height(30)))
			{
				ApplyPreview();
			}
		}
		EditorGUILayout.EndHorizontal();
	}
	private void EnforceValidCenterModeForSource()
	{
		if (m_SourceMode == SourceMode.Prefab && m_CenterMode == CenterMode.SelectionAverage)
		{
			m_CenterMode = m_AnchorTransform != null ? CenterMode.TransformAnchor : CenterMode.CustomPoint;
		}
	}
	private void OnSelectionChange()
	{
		Repaint();
		SceneView.RepaintAll();
	}
	private void OnDestroy()
	{
		if (m_HasPendingPreview)
		{
			ApplyPreview();
		}
	}
	private void LoadPrefs()
	{
		m_SourceMode = (SourceMode)EditorPrefs.GetInt(k_PrefPrefix + "SourceMode", (int)SourceMode.Selection);
		m_SpawnCount = Mathf.Max(1, EditorPrefs.GetInt(k_PrefPrefix + "SpawnCount", 10));
		string prefabGuid = EditorPrefs.GetString(k_PrefPrefix + "PrefabGuid", string.Empty);
		if (!string.IsNullOrEmpty(prefabGuid))
		{
			string prefabPath = AssetDatabase.GUIDToAssetPath(prefabGuid);
			if (!string.IsNullOrEmpty(prefabPath))
			{
				m_Prefab = AssetDatabase.LoadAssetAtPath<GameObject>(prefabPath);
			}
		}
		m_CenterMode = (CenterMode)EditorPrefs.GetInt(k_PrefPrefix + "CenterMode", (int)CenterMode.SelectionAverage);
		float cx = EditorPrefs.GetFloat(k_PrefPrefix + "CustomCenterX", 0f);
		float cy = EditorPrefs.GetFloat(k_PrefPrefix + "CustomCenterY", 0f);
		float cz = EditorPrefs.GetFloat(k_PrefPrefix + "CustomCenterZ", 0f);
		m_CustomCenter = new Vector3(cx, cy, cz);
		m_AreaMode = (AreaMode)EditorPrefs.GetInt(k_PrefPrefix + "AreaMode", (int)AreaMode.Radius);
		m_RadiusAxes = (RadiusAxes)EditorPrefs.GetInt(k_PrefPrefix + "RadiusAxes", (int)RadiusAxes.XZ);
		m_Radius = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "Radius", 5f));
		float vx = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "VolumeX", 10f));
		float vy = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "VolumeY", 10f));
		float vz = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "VolumeZ", 10f));
		m_VolumeSize = new Vector3(vx, vy, vz);
		m_MinSpacing = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "MinSpacing", 0f));
		m_RandomScatter = EditorPrefs.GetBool(k_PrefPrefix + "RandomScatter", false);
		m_IncludeInactive = EditorPrefs.GetBool(k_PrefPrefix + "IncludeInactive", false);
		m_MoveAboveCollisions = EditorPrefs.GetBool(k_PrefPrefix + "MoveAboveCollisions", false);
		m_SurfaceOffset = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "SurfaceOffset", 0f));
		m_CollisionMask = EditorPrefs.GetInt(k_PrefPrefix + "CollisionMask", ~0);
		m_ShowPreviewAppearance = EditorPrefs.GetBool(k_PrefPrefix + "ShowPreviewAppearance", false);
		float r = EditorPrefs.GetFloat(k_PrefPrefix + "ColorR", 0.15f);
		float g = EditorPrefs.GetFloat(k_PrefPrefix + "ColorG", 0.9f);
		float b = EditorPrefs.GetFloat(k_PrefPrefix + "ColorB", 1f);
		m_PreviewColor = new Color(r, g, b, 1f);
		m_PreviewOpacity = Mathf.Clamp01(EditorPrefs.GetFloat(k_PrefPrefix + "PreviewOpacity", 0.12f));
	}
	private void SavePrefs()
	{
		EditorPrefs.SetInt(k_PrefPrefix + "SourceMode", (int)m_SourceMode);
		EditorPrefs.SetInt(k_PrefPrefix + "SpawnCount", m_SpawnCount);
		string prefabGuid = string.Empty;
		if (m_Prefab != null)
		{
			string prefabPath = AssetDatabase.GetAssetPath(m_Prefab);
			if (!string.IsNullOrEmpty(prefabPath))
			{
				prefabGuid = AssetDatabase.AssetPathToGUID(prefabPath);
			}
		}
		EditorPrefs.SetString(k_PrefPrefix + "PrefabGuid", prefabGuid);
		EditorPrefs.SetInt(k_PrefPrefix + "CenterMode", (int)m_CenterMode);
		EditorPrefs.SetFloat(k_PrefPrefix + "CustomCenterX", m_CustomCenter.x);
		EditorPrefs.SetFloat(k_PrefPrefix + "CustomCenterY", m_CustomCenter.y);
		EditorPrefs.SetFloat(k_PrefPrefix + "CustomCenterZ", m_CustomCenter.z);
		EditorPrefs.SetInt(k_PrefPrefix + "AreaMode", (int)m_AreaMode);
		EditorPrefs.SetInt(k_PrefPrefix + "RadiusAxes", (int)m_RadiusAxes);
		EditorPrefs.SetFloat(k_PrefPrefix + "Radius", m_Radius);
		EditorPrefs.SetFloat(k_PrefPrefix + "VolumeX", m_VolumeSize.x);
		EditorPrefs.SetFloat(k_PrefPrefix + "VolumeY", m_VolumeSize.y);
		EditorPrefs.SetFloat(k_PrefPrefix + "VolumeZ", m_VolumeSize.z);
		EditorPrefs.SetFloat(k_PrefPrefix + "MinSpacing", m_MinSpacing);
		EditorPrefs.SetBool(k_PrefPrefix + "RandomScatter", m_RandomScatter);
		EditorPrefs.SetBool(k_PrefPrefix + "IncludeInactive", m_IncludeInactive);
		EditorPrefs.SetBool(k_PrefPrefix + "MoveAboveCollisions", m_MoveAboveCollisions);
		EditorPrefs.SetFloat(k_PrefPrefix + "SurfaceOffset", m_SurfaceOffset);
		EditorPrefs.SetInt(k_PrefPrefix + "CollisionMask", m_CollisionMask.value);
		EditorPrefs.SetBool(k_PrefPrefix + "ShowPreviewAppearance", m_ShowPreviewAppearance);
		EditorPrefs.SetFloat(k_PrefPrefix + "ColorR", m_PreviewColor.r);
		EditorPrefs.SetFloat(k_PrefPrefix + "ColorG", m_PreviewColor.g);
		EditorPrefs.SetFloat(k_PrefPrefix + "ColorB", m_PreviewColor.b);
		EditorPrefs.SetFloat(k_PrefPrefix + "PreviewOpacity", m_PreviewOpacity);
	}
	private Vector3 ResolveCurrentCenter(List<Transform> fallbackTargets)
	{
		if (m_CenterMode == CenterMode.TransformAnchor && m_AnchorTransform != null)
		{
			return m_AnchorTransform.position;
		}
		if (m_CenterMode == CenterMode.CustomPoint)
		{
			return m_CustomCenter;
		}
		if (m_SourceMode == SourceMode.Prefab)
		{
			return m_CustomCenter;
		}
		if (m_HasPendingPreview && !m_PendingIsPrefabSpawn && m_OriginalPositions.Count > 0)
		{
			Vector3 origAvg = Vector3.zero;
			int count = 0;
			foreach (KeyValuePair<Transform, Vector3> entry in m_OriginalPositions)
			{
				if (entry.Key != null)
				{
					origAvg += entry.Value;
					count++;
				}
			}
			if (count > 0)
			{
				return origAvg / count;
			}
		}
		return ComputeSelectionAverage(fallbackTargets);
	}
	private Vector3 ComputeSelectionAverage(List<Transform> targets)
	{
		if (targets == null || targets.Count == 0)
		{
			return Vector3.zero;
		}
		Vector3 sum = Vector3.zero;
		for (int i = 0; i < targets.Count; i++)
		{
			sum += targets[i].position;
		}
		return sum / targets.Count;
	}
	private void OnSceneGUI(SceneView sceneView)
	{
		List<Transform> currentTargets = GetTopLevelTargets();
		bool hasValidTargets = m_HasPendingPreview
			|| (m_SourceMode == SourceMode.Selection && currentTargets.Count > 0)
			|| m_SourceMode == SourceMode.Prefab;
		if (!hasValidTargets) return;
		Vector3 previewCenter = m_HasPendingPreview
			? m_CachedCenter
			: ResolveCurrentCenter(currentTargets);
		EditorGUI.BeginChangeCheck();
		Vector3 newCenter = Handles.PositionHandle(previewCenter, Quaternion.identity);
		if (EditorGUI.EndChangeCheck())
		{
			if (m_CenterMode == CenterMode.TransformAnchor && m_AnchorTransform != null)
			{
				Undo.RecordObject(m_AnchorTransform, "Move GoScatter Anchor");
				m_AnchorTransform.position = newCenter;
			}
			else
			{
				m_CenterMode = CenterMode.CustomPoint;
				m_CustomCenter = newCenter;
				SavePrefs();
			}
			previewCenter = newCenter;
			if (m_HasPendingPreview)
			{
				// Only move the volume; objects are re-scattered when Preview is clicked
				m_CachedCenter = newCenter;
			}
			Repaint();
		}
		Color wireColor = new Color(m_PreviewColor.r, m_PreviewColor.g, m_PreviewColor.b, 0.95f);
		Color fillColor = new Color(m_PreviewColor.r, m_PreviewColor.g, m_PreviewColor.b, m_PreviewOpacity);
		if (m_AreaMode == AreaMode.Radius)
		{
			switch (m_RadiusAxes)
			{
				case RadiusAxes.XZ:
					DrawHighlightedDisc(previewCenter, Vector3.up, m_Radius, wireColor, fillColor);
					break;
				case RadiusAxes.XY:
					DrawHighlightedDisc(previewCenter, Vector3.forward, m_Radius, wireColor, fillColor);
					break;
				case RadiusAxes.YZ:
					DrawHighlightedDisc(previewCenter, Vector3.right, m_Radius, wireColor, fillColor);
					break;
				case RadiusAxes.XYZ:
					DrawHighlightedDisc(previewCenter, Vector3.up, m_Radius, wireColor, fillColor);
					DrawHighlightedDisc(previewCenter, Vector3.forward, m_Radius, wireColor, fillColor);
					DrawHighlightedDisc(previewCenter, Vector3.right, m_Radius, wireColor, fillColor);
					break;
			}
		}
		else
		{
			DrawHighlightedBox(previewCenter, m_VolumeSize, wireColor, fillColor);
		}
		float capSize = HandleUtility.GetHandleSize(previewCenter) * 0.1f;
		Handles.color = new Color(1f, 0.85f, 0.2f, 1f);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, previewCenter - Vector3.right * capSize, previewCenter + Vector3.right * capSize);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, previewCenter - Vector3.up * capSize, previewCenter + Vector3.up * capSize);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, previewCenter - Vector3.forward * capSize, previewCenter + Vector3.forward * capSize);
	}
	private void DrawHighlightedDisc(Vector3 center, Vector3 normal, float radius, Color wireColor, Color fillColor)
	{
		if (radius <= 0f) return;
		if (fillColor.a > 0f)
		{
			Handles.color = fillColor;
			Handles.DrawSolidDisc(center, normal, radius);
		}
		Vector3 tangent = Vector3.Cross(normal, Mathf.Abs(Vector3.Dot(normal, Vector3.up)) > 0.99f ? Vector3.forward : Vector3.up)
			.normalized;
		Vector3 bitangent = Vector3.Cross(normal, tangent).normalized;
		Vector3[] ringPoints = new Vector3[k_CircleSegments + 1];
		for (int i = 0; i <= k_CircleSegments; i++)
		{
			float angle = (i / (float)k_CircleSegments) * Mathf.PI * 2f;
			ringPoints[i] = center + (tangent * Mathf.Cos(angle) + bitangent * Mathf.Sin(angle)) * radius;
		}
		Handles.color = wireColor;
		Handles.DrawAAPolyLine(k_PreviewLineWidth, ringPoints);
	}
	private void DrawHighlightedBox(Vector3 center, Vector3 size, Color wireColor, Color fillColor)
	{
		Vector3 half = size * 0.5f;
		Vector3 p000 = center + new Vector3(-half.x, -half.y, -half.z);
		Vector3 p100 = center + new Vector3(half.x, -half.y, -half.z);
		Vector3 p110 = center + new Vector3(half.x, half.y, -half.z);
		Vector3 p010 = center + new Vector3(-half.x, half.y, -half.z);
		Vector3 p001 = center + new Vector3(-half.x, -half.y, half.z);
		Vector3 p101 = center + new Vector3(half.x, -half.y, half.z);
		Vector3 p111 = center + new Vector3(half.x, half.y, half.z);
		Vector3 p011 = center + new Vector3(-half.x, half.y, half.z);
		if (fillColor.a > 0f)
		{
			Color noOutline = new Color(0f, 0f, 0f, 0f);
			Handles.DrawSolidRectangleWithOutline(new Vector3[] { p000, p010, p110, p100 }, fillColor, noOutline);
			Handles.DrawSolidRectangleWithOutline(new Vector3[] { p001, p101, p111, p011 }, fillColor, noOutline);
			Handles.DrawSolidRectangleWithOutline(new Vector3[] { p000, p001, p011, p010 }, fillColor, noOutline);
			Handles.DrawSolidRectangleWithOutline(new Vector3[] { p100, p110, p111, p101 }, fillColor, noOutline);
			Handles.DrawSolidRectangleWithOutline(new Vector3[] { p010, p011, p111, p110 }, fillColor, noOutline);
			Handles.DrawSolidRectangleWithOutline(new Vector3[] { p000, p100, p101, p001 }, fillColor, noOutline);
		}
		Handles.color = wireColor;
		Handles.DrawAAPolyLine(k_PreviewLineWidth, p000, p100, p110, p010, p000);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, p001, p101, p111, p011, p001);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, p000, p001);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, p100, p101);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, p110, p111);
		Handles.DrawAAPolyLine(k_PreviewLineWidth, p010, p011);
	}
	private void RunPreview(List<Transform> currentTargets)
	{
		if (!m_HasPendingPreview)
		{
			m_OriginalPositions.Clear();
			m_SpawnedPreviewObjects.Clear();
			m_PendingIsPrefabSpawn = (m_SourceMode == SourceMode.Prefab);
			if (m_PendingIsPrefabSpawn)
			{
				if (m_Prefab == null) return;
				m_CachedCenter = ResolveCurrentCenter(currentTargets);
				SyncSpawnedPreviewCount();
			}
			else
			{
				if (currentTargets.Count == 0) return;
				for (int i = 0; i < currentTargets.Count; i++)
				{
					Transform t = currentTargets[i];
					m_OriginalPositions[t] = t.position;
				}
				m_CachedCenter = ResolveCurrentCenter(currentTargets);
			}
			m_HasPendingPreview = true;
		}
		else
		{
			m_CachedCenter = ResolveCurrentCenter(currentTargets);
			if (m_PendingIsPrefabSpawn)
			{
				SyncSpawnedPreviewCount();
			}
		}
		List<Transform> targets = new List<Transform>();
		if (m_PendingIsPrefabSpawn)
		{
			for (int i = 0; i < m_SpawnedPreviewObjects.Count; i++)
			{
				if (m_SpawnedPreviewObjects[i] != null)
				{
					targets.Add(m_SpawnedPreviewObjects[i]);
				}
			}
		}
		else
		{
			foreach (Transform t in m_OriginalPositions.Keys)
			{
				if (t != null)
				{
					targets.Add(t);
				}
			}
		}
		if (targets.Count == 0)
		{
			ClearPendingState();
			return;
		}
		if (m_AreaMode == AreaMode.Radius)
		{
			DistributeInRadius(targets);
		}
		else
		{
			DistributeInVolume(targets);
		}
		if (m_MoveAboveCollisions)
		{
			LiftTargetsAboveCollisions(targets);
		}
		SceneView.RepaintAll();
	}
	private void SyncSpawnedPreviewCount()
	{
// Clean up any null entries if user deleted an instance manually during preview
		for (int i = m_SpawnedPreviewObjects.Count - 1; i >= 0; i--)
		{
			if (m_SpawnedPreviewObjects[i] == null)
			{
				m_SpawnedPreviewObjects.RemoveAt(i);
			}
		}
// Update parent on existing instances in case user changed m_SpawnParent mid-preview
		for (int i = 0; i < m_SpawnedPreviewObjects.Count; i++)
		{
			if (m_SpawnedPreviewObjects[i].parent != m_SpawnParent)
			{
				m_SpawnedPreviewObjects[i].SetParent(m_SpawnParent, true);
			}
		}
// Destroy excess instances if m_SpawnCount was lowered
		while (m_SpawnedPreviewObjects.Count > m_SpawnCount)
		{
			int lastIndex = m_SpawnedPreviewObjects.Count - 1;
			Transform extra = m_SpawnedPreviewObjects[lastIndex];
			m_SpawnedPreviewObjects.RemoveAt(lastIndex);
			if (extra != null)
			{
				DestroyImmediate(extra.gameObject);
			}
		}
// Instantiate new prefab instances if more are needed
		while (m_SpawnedPreviewObjects.Count < m_SpawnCount && m_Prefab != null)
		{
			GameObject instance = (GameObject)PrefabUtility.InstantiatePrefab(m_Prefab);
			if (instance == null) break;
			if (m_SpawnParent != null)
			{
				instance.transform.SetParent(m_SpawnParent, false);
			}
			instance.transform.position = m_CachedCenter;
			m_OriginalPositions[instance.transform] = m_CachedCenter;
			m_SpawnedPreviewObjects.Add(instance.transform);
		}
	}
	private void DistributeInRadius(List<Transform> targets)
	{
		int count = targets.Count;
		List<Vector3> placedPositions = new List<Vector3>(count);
		if (m_RadiusAxes == RadiusAxes.XYZ)
		{
			if (m_RandomScatter)
			{
				for (int i = 0; i < count; i++)
				{
					Vector3 chosenPos = SampleBestSpacedPosition(
							placedPositions,
							() => m_CachedCenter + Random.insideUnitSphere * m_Radius
						);
					placedPositions.Add(chosenPos);
					targets[i].position = chosenPos;
				}
			}
			else
			{
				float goldenAngle = Mathf.PI * (3f - Mathf.Sqrt(5f));
				for (int i = 0; i < count; i++)
				{
					float t = (i + 0.5f) / count;
					float r = m_Radius * Mathf.Pow(t, 1f / 3f);
					float yDir = 1f - 2f * t;
					float radialSlice = Mathf.Sqrt(Mathf.Max(0f, 1f - yDir * yDir));
					float theta = i * goldenAngle;
					Vector3 offset = new Vector3(
							Mathf.Cos(theta) * radialSlice,
							yDir,
							Mathf.Sin(theta) * radialSlice
						) * r;
					targets[i].position = m_CachedCenter + offset;
				}
			}
		}
		else
		{
			float goldenAngle = Mathf.PI * (3f - Mathf.Sqrt(5f));
			for (int i = 0; i < count; i++)
			{
				Vector3 basePos = m_PendingIsPrefabSpawn
					? m_CachedCenter
					: m_OriginalPositions[targets[i]];
				if (m_RandomScatter)
				{
					Vector3 chosenPos = SampleBestSpacedPosition(
							placedPositions,
							() => Map2DRadiusToWorld(Random.insideUnitCircle * m_Radius, basePos)
						);
					placedPositions.Add(chosenPos);
					targets[i].position = chosenPos;
				}
				else
				{
					float distance = m_Radius * Mathf.Sqrt((i + 0.5f) / count);
					float theta = i * goldenAngle;
					Vector2 point2D = new Vector2(Mathf.Cos(theta) * distance, Mathf.Sin(theta) * distance);
					targets[i].position = Map2DRadiusToWorld(point2D, basePos);
				}
			}
		}
	}
	private Vector3 Map2DRadiusToWorld(Vector2 point2D, Vector3 basePos)
	{
		switch (m_RadiusAxes)
		{
			case RadiusAxes.XY:
				return new Vector3(
						m_CachedCenter.x + point2D.x,
						m_CachedCenter.y + point2D.y,
						basePos.z
					);
			case RadiusAxes.YZ:
				return new Vector3(
						basePos.x,
						m_CachedCenter.y + point2D.x,
						m_CachedCenter.z + point2D.y
					);
			case RadiusAxes.XZ:
			default:
				return new Vector3(
						m_CachedCenter.x + point2D.x,
						basePos.y,
						m_CachedCenter.z + point2D.y
					);
		}
	}
	private void DistributeInVolume(List<Transform> targets)
	{
		int count = targets.Count;
		Vector3 halfExtents = m_VolumeSize * 0.5f;
		if (m_RandomScatter)
		{
			List<Vector3> placedPositions = new List<Vector3>(count);
			for (int i = 0; i < count; i++)
			{
				Vector3 chosenPos = SampleBestSpacedPosition(
						placedPositions,
						() => m_CachedCenter + new Vector3(
								Random.Range(-halfExtents.x, halfExtents.x),
								Random.Range(-halfExtents.y, halfExtents.y),
								Random.Range(-halfExtents.z, halfExtents.z)
							)
					);
				placedPositions.Add(chosenPos);
				targets[i].position = chosenPos;
			}
		}
		else
		{
			GetProportionalGridCounts(count, m_VolumeSize, out int nx, out int ny, out int nz);
			for (int i = 0; i < count; i++)
			{
				int ix = i % nx;
				int iy = (i / nx) % ny;
				int iz = i / (nx * ny);
				float tx = nx > 1 ? (ix / (float)(nx - 1)) - 0.5f : 0f;
				float ty = ny > 1 ? (iy / (float)(ny - 1)) - 0.5f : 0f;
				float tz = nz > 1 ? (iz / (float)(nz - 1)) - 0.5f : 0f;
				Vector3 offset = new Vector3(
						tx * m_VolumeSize.x,
						ty * m_VolumeSize.y,
						tz * m_VolumeSize.z
					);
				targets[i].position = m_CachedCenter + offset;
			}
		}
	}
	private void LiftTargetsAboveCollisions(List<Transform> targets)
	{
		HashSet<Transform> ignoredRoots = new HashSet<Transform>(targets);
		for (int i = 0; i < targets.Count; i++)
		{
			Transform target = targets[i];
			if (target == null) continue;
			target.position = ResolveAboveColliders(target, target.position, ignoredRoots, m_SurfaceOffset);
		}
	}
	private Vector3 ResolveAboveColliders(Transform target, Vector3 candidatePos, HashSet<Transform> ignoredRoots, float clearance)
	{
		Vector3 resolvedPos = candidatePos;
		GetTargetBoundsMetrics(target, out Vector3 halfExtents, out float pivotToBottomOffset);
		Terrain[] terrains = Terrain.activeTerrains;
		if (terrains != null)
		{
			for (int i = 0; i < terrains.Length; i++)
			{
				Terrain terrain = terrains[i];
				if (terrain == null || terrain.terrainData == null) continue;
				int terrainLayerBit = 1 << terrain.gameObject.layer;
				if ((m_CollisionMask.value & terrainLayerBit) == 0) continue;
				Vector3 tPos = terrain.transform.position;
				Vector3 tSize = terrain.terrainData.size;
				if (resolvedPos.x >= tPos.x && resolvedPos.x <= tPos.x + tSize.x &&
				    resolvedPos.z >= tPos.z && resolvedPos.z <= tPos.z + tSize.z)
				{
					float minTerrainY = terrain.SampleHeight(resolvedPos) + tPos.y + pivotToBottomOffset + clearance;
					if (resolvedPos.y < minTerrainY)
					{
						resolvedPos.y = minTerrainY;
					}
				}
			}
		}
		for (int pass = 0; pass < k_MaxLiftPasses; pass++)
		{
			Vector3 boxCenter = resolvedPos + Vector3.up * (halfExtents.y - pivotToBottomOffset);
			Collider[] hits = Physics.OverlapBox(
					boxCenter,
					halfExtents,
					target.rotation,
					m_CollisionMask,
					QueryTriggerInteraction.Ignore
				);
			float highestHitTopY = float.MinValue;
			bool foundObstacle = false;
			for (int i = 0; i < hits.Length; i++)
			{
				Collider col = hits[i];
				if (col == null || col is TerrainCollider || IsChildOfIgnoredRoot(col.transform, ignoredRoots))
				{
					continue;
				}
				float topY = col.bounds.max.y;
				if (topY > highestHitTopY)
				{
					highestHitTopY = topY;
					foundObstacle = true;
				}
			}
			if (!foundObstacle) break;
			float requiredY = highestHitTopY + pivotToBottomOffset + clearance;
			if (requiredY <= resolvedPos.y + 0.0001f) break;
			resolvedPos.y = requiredY;
		}
		return resolvedPos;
	}
	private void GetTargetBoundsMetrics(Transform target, out Vector3 halfExtents, out float pivotToBottomOffset)
	{
		Bounds combinedBounds = new Bounds(target.position, Vector3.zero);
		bool hasBounds = false;
		Collider[] colliders = target.GetComponentsInChildren<Collider>(m_IncludeInactive);
		for (int i = 0; i < colliders.Length; i++)
		{
			if (colliders[i] == null || colliders[i].isTrigger) continue;
			if (!hasBounds)
			{
				combinedBounds = colliders[i].bounds;
				hasBounds = true;
			}
			else
			{
				combinedBounds.Encapsulate(colliders[i].bounds);
			}
		}
		if (!hasBounds)
		{
			Renderer[] renderers = target.GetComponentsInChildren<Renderer>(m_IncludeInactive);
			for (int i = 0; i < renderers.Length; i++)
			{
				if (renderers[i] == null) continue;
				if (!hasBounds)
				{
					combinedBounds = renderers[i].bounds;
					hasBounds = true;
				}
				else
				{
					combinedBounds.Encapsulate(renderers[i].bounds);
				}
			}
		}
		if (!hasBounds)
		{
			halfExtents = new Vector3(0.05f, 0.05f, 0.05f);
			pivotToBottomOffset = 0f;
			return;
		}
		halfExtents = Vector3.Max(combinedBounds.extents, new Vector3(0.01f, 0.01f, 0.01f));
		pivotToBottomOffset = Mathf.Max(0f, target.position.y - combinedBounds.min.y);
	}
	private bool IsChildOfIgnoredRoot(Transform candidate, HashSet<Transform> ignoredRoots)
	{
		Transform current = candidate;
		while (current != null)
		{
			if (ignoredRoots.Contains(current))
			{
				return true;
			}
			current = current.parent;
		}
		return false;
	}
	private Vector3 SampleBestSpacedPosition(List<Vector3> placedPositions, System.Func<Vector3> candidateGenerator)
	{
		if (m_MinSpacing <= 0f || placedPositions.Count == 0)
		{
			return candidateGenerator();
		}
		float minSpacingSqr = m_MinSpacing * m_MinSpacing;
		Vector3 bestCandidate = Vector3.zero;
		float bestNearestDistSqr = -1f;
		for (int attempt = 0; attempt < k_MaxPlacementAttempts; attempt++)
		{
			Vector3 candidate = candidateGenerator();
			float nearestDistSqr = float.MaxValue;
			for (int j = 0; j < placedPositions.Count; j++)
			{
				float distSqr = (candidate - placedPositions[j]).sqrMagnitude;
				if (distSqr < nearestDistSqr)
				{
					nearestDistSqr = distSqr;
				}
			}
			if (nearestDistSqr >= minSpacingSqr)
			{
				return candidate;
			}
			if (nearestDistSqr > bestNearestDistSqr)
			{
				bestNearestDistSqr = nearestDistSqr;
				bestCandidate = candidate;
			}
		}
		return bestCandidate;
	}
	private void GetProportionalGridCounts(int count, Vector3 size, out int nx, out int ny, out int nz)
	{
		float sx = size.x > 0.0001f ? size.x : 0f;
		float sy = size.y > 0.0001f ? size.y : 0f;
		float sz = size.z > 0.0001f ? size.z : 0f;
		int activeAxes = (sx > 0f ? 1 : 0) + (sy > 0f ? 1 : 0) + (sz > 0f ? 1 : 0);
		if (activeAxes == 0 || count <= 1)
		{
			nx = 1;
			ny = 1;
			nz = 1;
			return;
		}
		float product = (sx > 0f ? sx : 1f) * (sy > 0f ? sy : 1f) * (sz > 0f ? sz : 1f);
		float scale = Mathf.Pow(count / product, 1f / activeAxes);
		nx = sx > 0f ? Mathf.Max(1, Mathf.RoundToInt(sx * scale)) : 1;
		ny = sy > 0f ? Mathf.Max(1, Mathf.RoundToInt(sy * scale)) : 1;
		nz = sz > 0f ? Mathf.Max(1, Mathf.RoundToInt(sz * scale)) : 1;
		while (nx * ny * nz < count)
		{
			float rx = sx > 0f ? sx / nx : -1f;
			float ry = sy > 0f ? sy / ny : -1f;
			float rz = sz > 0f ? sz / nz : -1f;
			if (rx >= ry && rx >= rz) nx++;
			else if (ry >= rx && ry >= rz) ny++;
			else nz++;
		}
	}
	private void RevertPreview()
	{
		if (m_PendingIsPrefabSpawn)
		{
			for (int i = 0; i < m_SpawnedPreviewObjects.Count; i++)
			{
				if (m_SpawnedPreviewObjects[i] != null)
				{
					DestroyImmediate(m_SpawnedPreviewObjects[i].gameObject);
				}
			}
		}
		else
		{
			foreach (KeyValuePair<Transform, Vector3> entry in m_OriginalPositions)
			{
				if (entry.Key != null)
				{
					entry.Key.position = entry.Value;
				}
			}
		}
		ClearPendingState();
		SceneView.RepaintAll();
	}
	private void ApplyPreview()
	{
		if (m_PendingIsPrefabSpawn)
		{
			for (int i = 0; i < m_SpawnedPreviewObjects.Count; i++)
			{
				Transform spawned = m_SpawnedPreviewObjects[i];
				if (spawned != null)
				{
					Undo.RegisterCreatedObjectUndo(
							spawned.gameObject,
							m_RandomScatter ? "Scatter Prefabs Randomly" : "Distribute Prefabs Evenly"
						);
				}
			}
		}
		else
		{
			List<Transform> validTransforms = new List<Transform>();
			Dictionary<Transform, Vector3> previewPositions = new Dictionary<Transform, Vector3>();
			foreach (KeyValuePair<Transform, Vector3> entry in m_OriginalPositions)
			{
				if (entry.Key != null)
				{
					validTransforms.Add(entry.Key);
					previewPositions[entry.Key] = entry.Key.position;
					entry.Key.position = entry.Value;
				}
			}
			if (validTransforms.Count > 0)
			{
				Undo.RecordObjects(validTransforms.ToArray(), m_RandomScatter ? "Apply Random Scatter" : "Apply Even Distribution");
				for (int i = 0; i < validTransforms.Count; i++)
				{
					Transform t = validTransforms[i];
					t.position = previewPositions[t];
				}
			}
		}
		ClearPendingState();
		SceneView.RepaintAll();
	}
	private void ClearPendingState()
	{
		m_OriginalPositions.Clear();
		m_SpawnedPreviewObjects.Clear();
		m_HasPendingPreview = false;
		m_PendingIsPrefabSpawn = false;
	}
	private List<Transform> GetTopLevelTargets()
	{
		Transform[] topLevelTransforms = Selection.GetTransforms(
				SelectionMode.TopLevel | SelectionMode.Editable
			);
		List<Transform> targets = new List<Transform>(topLevelTransforms.Length);
		for (int i = 0; i < topLevelTransforms.Length; i++)
		{
			Transform t = topLevelTransforms[i];
			if (m_CenterMode == CenterMode.TransformAnchor && m_AnchorTransform != null && t == m_AnchorTransform)
			{
				continue;
			}
			if (m_IncludeInactive || t.gameObject.activeInHierarchy)
			{
				targets.Add(t);
			}
		}
		return targets;
	}
}
