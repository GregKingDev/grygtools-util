using GrygTools.Utils.Extensions;
using System.Collections.Generic;
using UnityEngine;
using Random = System.Random;

namespace GrygTools.Utils.Placement
{
	/// <summary>
	/// Shared scatter logic for the GrygScatter editor tool and runtime spawners.
	/// Distribution: points in an area, evenly or randomly with spacing.
	/// Surfaces: drop onto colliders below, lift above overlapping colliders, and clearance checks.
	/// Physics queries use shared buffers and are main thread only.
	/// </summary>
	public static class ScatterPlacement
	{
		public const int c_DefaultMaxAttempts = 40;

		private const int c_MaxLiftPasses = 8;
		private const float c_Skin = 0.02f;
		private const int c_BufferSize = 64;

		private static readonly Collider[] s_OverlapBuffer = new Collider[c_BufferSize];
		private static readonly RaycastHit[] s_HitBuffer = new RaycastHit[c_BufferSize];

#region Distribution

		/// <summary> Random offset from the area's center. </summary>
		public static Vector3 RandomOffset(in ScatterArea area, Random rng)
		{
			if (area.Shape == ScatterShape.Box)
			{
				Vector3 half = area.Size * 0.5f;
				return new Vector3(
						rng.NextFloat(-half.x, half.x),
						rng.NextFloat(-half.y, half.y),
						rng.NextFloat(-half.z, half.z)
					);
			}

			if (area.Axes == RadiusAxes.XYZ)
			{
				return rng.InsideUnitSphere() * area.Radius;
			}

			Vector2 point = rng.InsideUnitCircle() * area.Radius;
			return MapPlanar(area.Axes, point.x, point.y);
		}

		/// <summary>
		/// Offset from the area's center for item <paramref name="index"/> of <paramref name="count"/>, spread evenly:
		/// a golden-angle spiral for radius shapes, a proportional grid for boxes.
		/// </summary>
		public static Vector3 EvenOffset(in ScatterArea area, int index, int count)
		{
			if (count <= 0)
			{
				return Vector3.zero;
			}

			if (area.Shape == ScatterShape.Box)
			{
				Vector3 size = area.Size;
				GetProportionalGridCounts(count, size, out int nx, out int ny, out int nz);
				int ix = index % nx;
				int iy = (index / nx) % ny;
				int iz = index / (nx * ny);
				float tx = nx > 1 ? (ix / (float)(nx - 1)) - 0.5f : 0f;
				float ty = ny > 1 ? (iy / (float)(ny - 1)) - 0.5f : 0f;
				float tz = nz > 1 ? (iz / (float)(nz - 1)) - 0.5f : 0f;
				return new Vector3(tx * size.x, ty * size.y, tz * size.z);
			}

			float goldenAngle = Mathf.PI * (3f - Mathf.Sqrt(5f));
			float t = (index + 0.5f) / count;
			float theta = index * goldenAngle;

			if (area.Axes == RadiusAxes.XYZ)
			{
				float radius = area.Radius * Mathf.Pow(t, 1f / 3f);
				float yDir = 1f - 2f * t;
				float radialSlice = Mathf.Sqrt(Mathf.Max(0f, 1f - yDir * yDir));
				return new Vector3(Mathf.Cos(theta) * radialSlice, yDir, Mathf.Sin(theta) * radialSlice) * radius;
			}

			float distance = area.Radius * Mathf.Sqrt(t);
			return MapPlanar(area.Axes, Mathf.Cos(theta) * distance, Mathf.Sin(theta) * distance);
		}

		/// <summary>
		/// Random point in the area that tries to stay at least <paramref name="minSpacing"/> from every point in
		/// <paramref name="placed"/>. If no candidate fits, returns the candidate furthest from its nearest neighbour.
		/// Does not add the result to <paramref name="placed"/>.
		/// </summary>
		public static Vector3 RandomSpacedPoint(in ScatterArea area, Vector3 center, float minSpacing, List<Vector3> placed,
			Random rng, int maxAttempts = c_DefaultMaxAttempts)
		{
			Vector3 best = center + RandomOffset(area, rng);
			if (minSpacing <= 0f || placed == null || placed.Count == 0)
			{
				return best;
			}

			float minSpacingSqr = minSpacing * minSpacing;
			float bestNearestSqr = NearestSqrDistance(best, placed, false);
			for (int attempt = 1; attempt < maxAttempts && bestNearestSqr < minSpacingSqr; attempt++)
			{
				Vector3 candidate = center + RandomOffset(area, rng);
				float nearestSqr = NearestSqrDistance(candidate, placed, false);
				if (nearestSqr > bestNearestSqr)
				{
					bestNearestSqr = nearestSqr;
					best = candidate;
				}
			}
			return best;
		}

		/// <summary> Squared distance to the nearest point in <paramref name="points"/>, or float.MaxValue if there are none. </summary>
		public static float NearestSqrDistance(Vector3 point, List<Vector3> points, bool horizontalOnly)
		{
			float nearest = float.MaxValue;
			if (points == null)
			{
				return nearest;
			}

			for (int i = 0; i < points.Count; i++)
			{
				Vector3 delta = point - points[i];
				if (horizontalOnly)
				{
					delta.y = 0f;
				}

				float distSqr = delta.sqrMagnitude;
				if (distSqr < nearest)
				{
					nearest = distSqr;
				}
			}
			return nearest;
		}

#endregion

#region Surfaces

		/// <summary>
		/// Runtime placement: picks random points in the area, drops each onto the first surface below, and rejects points
		/// that are too steep, too close to <paramref name="placed"/> (horizontally), or overlap blockers.
		/// Only the yaw of <paramref name="areaRotation"/> is used. On success the position is added to <paramref name="placed"/>.
		/// </summary>
		/// <param name="itemRotation">Rotation of the object before any surface alignment. Usually a random yaw.</param>
		/// <param name="ignoredRoots">Transforms (and their children) that are neither surfaces nor blockers, such as the object itself.</param>
		/// <param name="requireSurface">When false, points with no surface below them are used as they are, leaving the object in mid-air.</param>
		/// <param name="isAllowed">Optional extra rule. Return false to reject a position and try another.</param>
		public static bool TryFindPlacement(in ScatterArea area, Vector3 center, Quaternion areaRotation,
			in SurfaceSettings surface, in Footprint footprint, Quaternion itemRotation, float minSpacing,
			List<Vector3> placed, Random rng, out Pose pose, HashSet<Transform> ignoredRoots = null,
			int maxAttempts = c_DefaultMaxAttempts, bool requireSurface = true, System.Predicate<Pose> isAllowed = null)
		{
			Quaternion areaYaw = YawOnly(areaRotation);
			float halfHeight = area.HalfHeight;
			float top = center.y + halfHeight;
			float bottom = center.y - halfHeight;
			float minSpacingSqr = minSpacing * minSpacing;

			for (int attempt = 0; attempt < maxAttempts; attempt++)
			{
				int blockerMask = surface.BlockerMask;
				Vector3 point = center + areaYaw * RandomOffset(area, rng);
				if (minSpacing > 0f && NearestSqrDistance(point, placed, true) < minSpacingSqr)
				{
					continue;
				}

				if (!TryDropToSurface(point, top, bottom, footprint, itemRotation, surface, ignoredRoots,
					    out pose, out Collider surfaceCollider))
				{
					if (requireSurface || surfaceCollider != null)
					{
						continue;
					}

					// In mid-air, surfaces block too. Otherwise objects could end up partly inside one.
					pose = new Pose(point, itemRotation);
					blockerMask |= surface.SurfaceMask;
				}

				if (isAllowed != null && !isAllowed(pose))
				{
					continue;
				}

				if (!HasClearance(pose.position, pose.rotation, footprint, blockerMask, surfaceCollider, ignoredRoots))
				{
					continue;
				}

				placed?.Add(pose.position);
				return true;
			}

			pose = default;
			return false;
		}

		/// <summary>
		/// Casts the footprint straight down from <paramref name="top"/> to <paramref name="bottom"/> at the XZ of
		/// <paramref name="point"/> and rests the object on the first surface hit. Colliders the cast starts inside are skipped.
		/// </summary>
		/// <param name="surfaceCollider">The surface hit. Also set when this returns false because the surface is too steep.</param>
		public static bool TryDropToSurface(Vector3 point, float top, float bottom, in Footprint footprint,
			Quaternion rotation, in SurfaceSettings surface, HashSet<Transform> ignoredRoots, out Pose pose,
			out Collider surfaceCollider)
		{
			pose = default;
			surfaceCollider = null;

			float distance = top - bottom;
			if (distance <= 0f)
			{
				return false;
			}

			Vector3 footprintOffset = rotation * new Vector3(footprint.Center.x, 0f, footprint.Center.z);
			Vector3 origin = new Vector3(point.x, top + c_Skin, point.z) + footprintOffset;
			Vector3 halfExtents = new Vector3(footprint.HalfExtents.x, c_Skin, footprint.HalfExtents.z);

			int hitCount = Physics.BoxCastNonAlloc(origin, halfExtents, Vector3.down, s_HitBuffer, rotation, distance,
				surface.SurfaceMask, QueryTriggerInteraction.Ignore);

			float nearestDistance = float.MaxValue;
			RaycastHit nearestHit = default;
			for (int i = 0; i < hitCount; i++)
			{
				RaycastHit hit = s_HitBuffer[i];
				// Zero distance means the cast started inside this collider.
				if (hit.distance <= 0f || hit.distance >= nearestDistance || IsIgnored(hit.collider.transform, ignoredRoots))
				{
					continue;
				}

				nearestDistance = hit.distance;
				nearestHit = hit;
			}

			if (nearestHit.collider == null)
			{
				return false;
			}

			// The box normal can come from an edge; prefer the normal directly under the pivot when it is on the same collider.
			Vector3 normal = nearestHit.normal;
			Ray centerRay = new Ray(new Vector3(point.x, top + c_Skin, point.z), Vector3.down);
			if (nearestHit.collider.Raycast(centerRay, out RaycastHit centerHit, distance + c_Skin * 2f))
			{
				normal = centerHit.normal;
			}

			surfaceCollider = nearestHit.collider;
			if (Vector3.Angle(normal, Vector3.up) > surface.MaxSlope)
			{
				return false;
			}

			float surfaceY = top - nearestDistance;
			Quaternion finalRotation = surface.AlignToSurfaceNormal
				? Quaternion.FromToRotation(Vector3.up, normal) * rotation
				: rotation;

			pose = new Pose(
					new Vector3(point.x, surfaceY + footprint.PivotToBottom + surface.SurfaceOffset, point.z),
					finalRotation
				);
			return true;
		}

		/// <summary>
		/// True when the footprint at the given pose overlaps nothing on <paramref name="blockerMask"/>.
		/// Terrain colliders, <paramref name="ignoredCollider"/> and anything under <paramref name="ignoredRoots"/> never block.
		/// </summary>
		public static bool HasClearance(Vector3 position, Quaternion rotation, in Footprint footprint, LayerMask blockerMask,
			Collider ignoredCollider = null, HashSet<Transform> ignoredRoots = null)
		{
			if (blockerMask.value == 0)
			{
				return true;
			}

			// Shrink by the skin and raise slightly so resting on the surface is not an overlap.
			Vector3 halfExtents = Vector3.Max(footprint.HalfExtents - Vector3.one * c_Skin, Vector3.one * 0.001f);
			Vector3 center = position + rotation * (footprint.Center + Vector3.up * c_Skin);

			int count = Physics.OverlapBoxNonAlloc(center, halfExtents, s_OverlapBuffer, rotation, blockerMask,
				QueryTriggerInteraction.Ignore);
			for (int i = 0; i < count; i++)
			{
				Collider collider = s_OverlapBuffer[i];
				if (collider == ignoredCollider || collider is TerrainCollider || IsIgnored(collider.transform, ignoredRoots))
				{
					continue;
				}
				return false;
			}
			return true;
		}

		/// <summary>
		/// Raises a position until the footprint sits on top of terrain and any overlapping colliders in <paramref name="mask"/>.
		/// Never lowers the position. This is the GrygScatter "Lift Above Collisions" behaviour.
		/// </summary>
		public static Vector3 LiftAboveColliders(Vector3 position, Quaternion rotation, in Footprint footprint, LayerMask mask,
			float clearance, HashSet<Transform> ignoredRoots = null)
		{
			Vector3 resolved = position;
			float pivotToBottom = footprint.PivotToBottom;

			Terrain[] terrains = Terrain.activeTerrains;
			for (int i = 0; i < terrains.Length; i++)
			{
				Terrain terrain = terrains[i];
				if (terrain == null || terrain.terrainData == null || (mask.value & (1 << terrain.gameObject.layer)) == 0)
				{
					continue;
				}

				Vector3 terrainPos = terrain.transform.position;
				Vector3 terrainSize = terrain.terrainData.size;
				if (resolved.x < terrainPos.x || resolved.x > terrainPos.x + terrainSize.x ||
				    resolved.z < terrainPos.z || resolved.z > terrainPos.z + terrainSize.z)
				{
					continue;
				}

				float minY = terrain.SampleHeight(resolved) + terrainPos.y + pivotToBottom + clearance;
				if (resolved.y < minY)
				{
					resolved.y = minY;
				}
			}

			for (int pass = 0; pass < c_MaxLiftPasses; pass++)
			{
				Vector3 boxCenter = resolved + rotation * footprint.Center;
				int count = Physics.OverlapBoxNonAlloc(boxCenter, footprint.HalfExtents, s_OverlapBuffer, rotation, mask,
					QueryTriggerInteraction.Ignore);

				float highestTop = float.MinValue;
				for (int i = 0; i < count; i++)
				{
					Collider collider = s_OverlapBuffer[i];
					if (collider is TerrainCollider || IsIgnored(collider.transform, ignoredRoots))
					{
						continue;
					}

					float topY = collider.bounds.max.y;
					if (topY > highestTop)
					{
						highestTop = topY;
					}
				}

				if (highestTop == float.MinValue)
				{
					break;
				}

				float requiredY = highestTop + pivotToBottom + clearance;
				if (requiredY <= resolved.y + 0.0001f)
				{
					break;
				}
				resolved.y = requiredY;
			}

			return resolved;
		}

#endregion

#region Helpers

		public static Quaternion YawOnly(Quaternion rotation)
		{
			return Quaternion.Euler(0f, rotation.eulerAngles.y, 0f);
		}

		private static Vector3 MapPlanar(RadiusAxes axes, float a, float b)
		{
			switch (axes)
			{
				case RadiusAxes.XY:
					return new Vector3(a, b, 0f);
				case RadiusAxes.YZ:
					return new Vector3(0f, a, b);
				case RadiusAxes.XZ:
				default:
					return new Vector3(a, 0f, b);
			}
		}

		private static bool IsIgnored(Transform candidate, HashSet<Transform> ignoredRoots)
		{
			if (ignoredRoots == null || ignoredRoots.Count == 0)
			{
				return false;
			}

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

		private static void GetProportionalGridCounts(int count, Vector3 size, out int nx, out int ny, out int nz)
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
				if (rx >= ry && rx >= rz)
				{
					nx++;
				}
				else if (ry >= rx && ry >= rz)
				{
					ny++;
				}
				else
				{
					nz++;
				}
			}
		}

#endregion
	}
}
