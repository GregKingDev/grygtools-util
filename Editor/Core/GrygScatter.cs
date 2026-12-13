using GrygTools.Utils.Placement;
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

	private enum SurfaceMode
	{
		None,
		LiftAboveCollisions,
		DropToSurface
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
	private const float k_PreviewLineWidth = 3.5f;
	private const int k_CircleSegments = 64;

	private SourceMode m_SourceMode = SourceMode.Selection;
	private GameObject m_Prefab = null;
	private int m_SpawnCount = 10;
	private Transform m_SpawnParent = null;

	private CenterMode m_CenterMode = CenterMode.SelectionAverage;
	private Transform m_AnchorTransform = null;
	private Vector3 m_CustomCenter = Vector3.zero;

	private ScatterShape m_AreaMode = ScatterShape.Radius;
	private RadiusAxes m_RadiusAxes = RadiusAxes.XZ;
	private float m_Radius = 5f;
	private float m_DropHeight = 10f;
	private Vector3 m_VolumeSize = new Vector3(10f, 10f, 10f);
	private float m_MinSpacing = 0f;

	private bool m_RandomScatter = false;
	private bool m_IncludeInactive = false;
	private SurfaceMode m_SurfaceMode = SurfaceMode.None;
	private float m_SurfaceOffset = 0f;
	private LayerMask m_CollisionMask = ~0;
	private LayerMask m_BlockerMask = 0;
	private float m_MaxSlope = 90f;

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

		m_AreaMode = (ScatterShape)EditorGUILayout.EnumPopup("Area Mode", m_AreaMode);

		if (m_AreaMode == ScatterShape.Radius)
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
		m_SurfaceMode = (SurfaceMode)EditorGUILayout.EnumPopup("Surface Placement", m_SurfaceMode);
		if (m_SurfaceMode != SurfaceMode.None)
		{
			EditorGUI.indentLevel++;
			m_SurfaceOffset = Mathf.Max(0f, EditorGUILayout.FloatField("Surface Offset", m_SurfaceOffset));

			bool isDrop = m_SurfaceMode == SurfaceMode.DropToSurface;
			m_CollisionMask = LayerMaskField(isDrop ? "Surface Layers" : "Collision Layers", m_CollisionMask);

			if (isDrop)
			{
				m_BlockerMask = LayerMaskField("Blocker Layers", m_BlockerMask);
				m_MaxSlope = EditorGUILayout.Slider("Max Slope", m_MaxSlope, 0f, 90f);
				if (m_AreaMode == ScatterShape.Radius && m_RadiusAxes == RadiusAxes.XZ)
				{
					m_DropHeight = Mathf.Max(0f, EditorGUILayout.FloatField("Drop Height", m_DropHeight));
				}

				EditorGUILayout.HelpBox(
						m_RandomScatter
							? "Drops from the top of the area onto the first surface below, retrying points that are too steep or overlap blockers. Matches runtime spawning."
							: "Drops each evenly spaced point onto the first surface below. Blockers are not checked; enable Random Scatter to preview runtime spawning.",
						UnityEditor.MessageType.None
					);
			}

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
		m_AreaMode = (ScatterShape)EditorPrefs.GetInt(k_PrefPrefix + "AreaMode", (int)ScatterShape.Radius);
		m_RadiusAxes = (RadiusAxes)EditorPrefs.GetInt(k_PrefPrefix + "RadiusAxes", (int)RadiusAxes.XZ);
		m_Radius = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "Radius", 5f));
		float vx = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "VolumeX", 10f));
		float vy = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "VolumeY", 10f));
		float vz = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "VolumeZ", 10f));
		m_VolumeSize = new Vector3(vx, vy, vz);
		m_MinSpacing = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "MinSpacing", 0f));
		m_RandomScatter = EditorPrefs.GetBool(k_PrefPrefix + "RandomScatter", false);
		m_IncludeInactive = EditorPrefs.GetBool(k_PrefPrefix + "IncludeInactive", false);
		// Older versions stored a single "Move Above Collisions" toggle.
		int legacySurfaceMode = EditorPrefs.GetBool(k_PrefPrefix + "MoveAboveCollisions", false)
			? (int)SurfaceMode.LiftAboveCollisions
			: (int)SurfaceMode.None;
		m_SurfaceMode = (SurfaceMode)EditorPrefs.GetInt(k_PrefPrefix + "SurfaceMode", legacySurfaceMode);
		m_SurfaceOffset = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "SurfaceOffset", 0f));
		m_CollisionMask = EditorPrefs.GetInt(k_PrefPrefix + "CollisionMask", ~0);
		m_BlockerMask = EditorPrefs.GetInt(k_PrefPrefix + "BlockerMask", 0);
		m_MaxSlope = Mathf.Clamp(EditorPrefs.GetFloat(k_PrefPrefix + "MaxSlope", 90f), 0f, 90f);
		m_DropHeight = Mathf.Max(0f, EditorPrefs.GetFloat(k_PrefPrefix + "DropHeight", 10f));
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
		EditorPrefs.SetInt(k_PrefPrefix + "SurfaceMode", (int)m_SurfaceMode);
		EditorPrefs.SetFloat(k_PrefPrefix + "SurfaceOffset", m_SurfaceOffset);
		EditorPrefs.SetInt(k_PrefPrefix + "CollisionMask", m_CollisionMask.value);
		EditorPrefs.SetInt(k_PrefPrefix + "BlockerMask", m_BlockerMask.value);
		EditorPrefs.SetFloat(k_PrefPrefix + "MaxSlope", m_MaxSlope);
		EditorPrefs.SetFloat(k_PrefPrefix + "DropHeight", m_DropHeight);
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
		if (m_AreaMode == ScatterShape.Radius)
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
		Distribute(targets);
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
	private ScatterArea BuildArea()
	{
		return new ScatterArea(m_AreaMode, m_RadiusAxes, m_Radius, m_DropHeight, m_VolumeSize);
	}
	private SurfaceSettings BuildSurfaceSettings()
	{
		// Rotation is never changed by the tool, so surface alignment stays off.
		return new SurfaceSettings(m_CollisionMask, m_BlockerMask, m_SurfaceOffset, false, m_MaxSlope);
	}
	private void Distribute(List<Transform> targets)
	{
		ScatterArea area = BuildArea();
		System.Random rng = new System.Random();
		if (m_SurfaceMode == SurfaceMode.DropToSurface && m_RandomScatter)
		{
			PlaceRandomlyOnSurfaces(targets, area, rng);
			return;
		}
		int count = targets.Count;
		bool isPlanarRadius = area.Shape == ScatterShape.Radius && area.Axes != RadiusAxes.XYZ;
		List<Vector3> placedPositions = new List<Vector3>(count);
		for (int i = 0; i < count; i++)
		{
			Vector3 point = m_RandomScatter
				? ScatterPlacement.RandomSpacedPoint(area, m_CachedCenter, m_MinSpacing, placedPositions, rng)
				: m_CachedCenter + ScatterPlacement.EvenOffset(area, i, count);
			placedPositions.Add(point);
			if (isPlanarRadius)
			{
				// Flat radius modes keep each object's own position on the axis the circle does not cover.
				Vector3 basePos = m_PendingIsPrefabSpawn ? m_CachedCenter : m_OriginalPositions[targets[i]];
				point = KeepOffAxis(point, basePos, area.Axes);
			}
			targets[i].position = point;
		}
		if (m_SurfaceMode == SurfaceMode.LiftAboveCollisions)
		{
			LiftTargetsAboveCollisions(targets);
		}
		else if (m_SurfaceMode == SurfaceMode.DropToSurface)
		{
			DropTargetsToSurfaces(targets, area);
		}
	}
	private static Vector3 KeepOffAxis(Vector3 point, Vector3 basePos, RadiusAxes axes)
	{
		switch (axes)
		{
			case RadiusAxes.XY:
				point.z = basePos.z;
				break;
			case RadiusAxes.YZ:
				point.x = basePos.x;
				break;
			case RadiusAxes.XZ:
				point.y = basePos.y;
				break;
		}
		return point;
	}
	private void LiftTargetsAboveCollisions(List<Transform> targets)
	{
		HashSet<Transform> ignoredRoots = new HashSet<Transform>(targets);
		for (int i = 0; i < targets.Count; i++)
		{
			Transform target = targets[i];
			if (target == null) continue;
			Footprint footprint = Footprint.Measure(target.gameObject, m_IncludeInactive);
			target.position = ScatterPlacement.LiftAboveColliders(
					target.position,
					target.rotation,
					footprint,
					m_CollisionMask,
					m_SurfaceOffset,
					ignoredRoots
				);
		}
	}
	private void DropTargetsToSurfaces(List<Transform> targets, ScatterArea area)
	{
		HashSet<Transform> ignoredRoots = new HashSet<Transform>(targets);
		SurfaceSettings surface = BuildSurfaceSettings();
		float top = m_CachedCenter.y + area.HalfHeight;
		float bottom = m_CachedCenter.y - area.HalfHeight;
		int failures = 0;
		for (int i = 0; i < targets.Count; i++)
		{
			Transform target = targets[i];
			if (target == null) continue;
			Footprint footprint = Footprint.Measure(target.gameObject, m_IncludeInactive);
			if (ScatterPlacement.TryDropToSurface(
					    target.position,
					    top,
					    bottom,
					    footprint,
					    target.rotation,
					    surface,
					    ignoredRoots,
					    out Pose pose,
					    out _
				    ))
			{
				target.position = pose.position;
			}
			else
			{
				failures++;
			}
		}
		LogPlacementFailures(failures);
	}
	private void PlaceRandomlyOnSurfaces(List<Transform> targets, ScatterArea area, System.Random rng)
	{
		HashSet<Transform> ignoredRoots = new HashSet<Transform>(targets);
		SurfaceSettings surface = BuildSurfaceSettings();
		List<Vector3> placedPositions = new List<Vector3>(targets.Count);
		int failures = 0;
		for (int i = 0; i < targets.Count; i++)
		{
			Transform target = targets[i];
			if (target == null) continue;
			Footprint footprint = Footprint.Measure(target.gameObject, m_IncludeInactive);
			if (ScatterPlacement.TryFindPlacement(
					    area,
					    m_CachedCenter,
					    Quaternion.identity,
					    surface,
					    footprint,
					    target.rotation,
					    m_MinSpacing,
					    placedPositions,
					    rng,
					    out Pose pose,
					    ignoredRoots
				    ))
			{
				target.position = pose.position;
			}
			else
			{
				// Leave it somewhere visible in the area so it can be found and fixed by hand.
				target.position = m_CachedCenter + ScatterPlacement.RandomOffset(area, rng);
				failures++;
			}
		}
		LogPlacementFailures(failures);
	}
	private static void LogPlacementFailures(int failures)
	{
		if (failures > 0)
		{
			Debug.LogWarning($"GrygScatter: {failures} object(s) found no valid surface in the area and were left unplaced.");
		}
	}
	private static LayerMask LayerMaskField(string label, LayerMask mask)
	{
		int tempMask = EditorGUILayout.MaskField(
				label,
				InternalEditorUtility.LayerMaskToConcatenatedLayersMask(mask),
				InternalEditorUtility.layers
			);
		return InternalEditorUtility.ConcatenatedLayersMaskToLayerMask(tempMask);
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
