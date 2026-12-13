using System.Collections.Generic;
using UnityEngine;

namespace GrygTools.Utils.Placement
{
	/// <summary>
	/// Unrotated bounds of an object relative to its pivot. Measure once per prefab and reuse.
	/// </summary>
	public readonly struct Footprint
	{
		private const float c_MinExtent = 0.01f;

		private static readonly List<Collider> s_Colliders = new List<Collider>();
		private static readonly List<Renderer> s_Renderers = new List<Renderer>();

		/// <summary> Bounds center relative to the pivot, in the object's unrotated space. </summary>
		public readonly Vector3 Center;

		/// <summary> Half size of the bounds in the object's unrotated space. </summary>
		public readonly Vector3 HalfExtents;

		/// <summary> Distance from the pivot down to the bottom of the bounds. Negative when the bounds start above the pivot. </summary>
		public float PivotToBottom => HalfExtents.y - Center.y;

		public static Footprint Default => new Footprint(Vector3.zero, new Vector3(0.05f, 0.05f, 0.05f));

		public Footprint(Vector3 center, Vector3 halfExtents)
		{
			Center = center;
			HalfExtents = Vector3.Max(halfExtents, new Vector3(c_MinExtent, c_MinExtent, c_MinExtent));
		}

		public Footprint Scaled(float scale)
		{
			return new Footprint(Center * scale, HalfExtents * scale);
		}

		/// <summary>
		/// Measures an instance's bounds with its rotation temporarily cleared. Non-trigger colliders are used when present,
		/// otherwise renderers. Returns <see cref="Default"/> when the object has neither.
		/// </summary>
		public static Footprint Measure(GameObject root, bool includeInactive = false)
		{
			if (root == null)
			{
				return Default;
			}

			Transform rootTransform = root.transform;
			Quaternion savedRotation = rootTransform.rotation;
			bool rotated = savedRotation != Quaternion.identity;

			root.GetComponentsInChildren(includeInactive, s_Colliders);
			bool hasColliders = false;
			for (int i = 0; i < s_Colliders.Count; i++)
			{
				if (!s_Colliders[i].isTrigger)
				{
					hasColliders = true;
					break;
				}
			}

			if (rotated)
			{
				rootTransform.rotation = Quaternion.identity;
				if (hasColliders)
				{
					Physics.SyncTransforms();
				}
			}

			Bounds bounds;
			bool hasBounds = hasColliders
				? TryGetColliderBounds(out bounds)
				: TryGetRendererBounds(root, includeInactive, out bounds);

			if (rotated)
			{
				rootTransform.rotation = savedRotation;
				if (hasColliders)
				{
					Physics.SyncTransforms();
				}
			}

			s_Colliders.Clear();
			s_Renderers.Clear();

			if (!hasBounds)
			{
				return Default;
			}

			return new Footprint(bounds.center - rootTransform.position, bounds.extents);
		}

		/// <summary>
		/// Measures a prefab asset without instantiating it. Enabled non-trigger colliders are used when present, otherwise renderers.
		/// The prefab's own root rotation and scale are included, so treat the prefab's authored pose as the unrotated state:
		/// the final rotation of an instance is placementRotation * prefab.transform.rotation.
		/// Returns <see cref="Default"/> when there is nothing to measure.
		/// </summary>
		public static Footprint MeasurePrefab(GameObject prefab)
		{
			if (prefab == null)
			{
				return Default;
			}

			Transform root = prefab.transform;
			Matrix4x4 worldToPivot = Matrix4x4.Translate(-root.position);
			Bounds bounds = default;
			bool hasBounds = false;

			// Nothing in a prefab asset counts as active in the hierarchy, so inactive children are filtered by hand.
			prefab.GetComponentsInChildren(true, s_Colliders);
			for (int i = 0; i < s_Colliders.Count; i++)
			{
				Collider collider = s_Colliders[i];
				if (collider.enabled && !collider.isTrigger && IsActiveInPrefab(collider.transform, root) &&
				    TryGetLocalBounds(collider, out Bounds local))
				{
					Encapsulate(worldToPivot * collider.transform.localToWorldMatrix, local, ref bounds, ref hasBounds);
				}
			}

			if (!hasBounds)
			{
				prefab.GetComponentsInChildren(true, s_Renderers);
				for (int i = 0; i < s_Renderers.Count; i++)
				{
					Renderer renderer = s_Renderers[i];
					if (renderer.enabled && IsActiveInPrefab(renderer.transform, root))
					{
						Encapsulate(worldToPivot * renderer.localToWorldMatrix, renderer.localBounds, ref bounds, ref hasBounds);
					}
				}
			}

			s_Colliders.Clear();
			s_Renderers.Clear();
			return hasBounds ? new Footprint(bounds.center, bounds.extents) : Default;
		}

		private static bool IsActiveInPrefab(Transform candidate, Transform root)
		{
			// The root's own active state is ignored; an inactive prefab can still be spawned and enabled.
			while (candidate != null && candidate != root)
			{
				if (!candidate.gameObject.activeSelf)
				{
					return false;
				}
				candidate = candidate.parent;
			}
			return true;
		}

		private static bool TryGetLocalBounds(Collider collider, out Bounds bounds)
		{
			switch (collider)
			{
				case BoxCollider box:
					bounds = new Bounds(box.center, box.size);
					return true;
				case SphereCollider sphere:
					bounds = new Bounds(sphere.center, Vector3.one * (sphere.radius * 2f));
					return true;
				case CapsuleCollider capsule:
					Vector3 size = Vector3.one * (capsule.radius * 2f);
					size[capsule.direction] = Mathf.Max(capsule.height, capsule.radius * 2f);
					bounds = new Bounds(capsule.center, size);
					return true;
				case CharacterController controller:
					float diameter = controller.radius * 2f;
					bounds = new Bounds(controller.center, new Vector3(diameter, Mathf.Max(controller.height, diameter), diameter));
					return true;
				case MeshCollider mesh when mesh.sharedMesh != null:
					bounds = mesh.sharedMesh.bounds;
					return true;
				default:
					bounds = default;
					return false;
			}
		}

		private static void Encapsulate(Matrix4x4 matrix, Bounds local, ref Bounds bounds, ref bool hasBounds)
		{
			for (int i = 0; i < 8; i++)
			{
				Vector3 corner = local.center + Vector3.Scale(local.extents, new Vector3(
						(i & 1) == 0 ? -1f : 1f,
						(i & 2) == 0 ? -1f : 1f,
						(i & 4) == 0 ? -1f : 1f
					));
				Vector3 point = matrix.MultiplyPoint3x4(corner);
				if (hasBounds)
				{
					bounds.Encapsulate(point);
				}
				else
				{
					bounds = new Bounds(point, Vector3.zero);
					hasBounds = true;
				}
			}
		}

		private static bool TryGetColliderBounds(out Bounds bounds)
		{
			bounds = default;
			bool hasBounds = false;
			for (int i = 0; i < s_Colliders.Count; i++)
			{
				Collider collider = s_Colliders[i];
				if (collider == null || collider.isTrigger)
				{
					continue;
				}

				if (!hasBounds)
				{
					bounds = collider.bounds;
					hasBounds = true;
				}
				else
				{
					bounds.Encapsulate(collider.bounds);
				}
			}
			return hasBounds;
		}

		private static bool TryGetRendererBounds(GameObject root, bool includeInactive, out Bounds bounds)
		{
			bounds = default;
			bool hasBounds = false;
			root.GetComponentsInChildren(includeInactive, s_Renderers);
			for (int i = 0; i < s_Renderers.Count; i++)
			{
				Renderer renderer = s_Renderers[i];
				if (renderer == null)
				{
					continue;
				}

				if (!hasBounds)
				{
					bounds = renderer.bounds;
					hasBounds = true;
				}
				else
				{
					bounds.Encapsulate(renderer.bounds);
				}
			}
			return hasBounds;
		}
	}
}
