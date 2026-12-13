using System;
using UnityEngine;

namespace GrygTools.Utils.Placement
{
	/// <summary>
	/// Rules for dropping objects onto surfaces.
	/// </summary>
	[Serializable]
	public struct SurfaceSettings
	{
		[Tooltip("Layers objects can land on. Terrain and props that may be stacked on belong here.")]
		[SerializeField]
		private LayerMask m_SurfaceMask;

		[Tooltip("Layers a placed object may not overlap. Terrain colliders are always ignored. Leave layers that are also surfaces out of this mask where possible.")]
		[SerializeField]
		private LayerMask m_BlockerMask;

		[Tooltip("Extra height added between the surface and the bottom of the object.")]
		[SerializeField]
		private float m_SurfaceOffset;

		[Tooltip("Tilt objects to match the surface they land on.")]
		[SerializeField]
		private bool m_AlignToSurfaceNormal;

		[Tooltip("Steepest surface, in degrees, an object may land on.")]
		[SerializeField]
		[Range(0f, 90f)]
		private float m_MaxSlope;

		public LayerMask SurfaceMask => m_SurfaceMask;
		public LayerMask BlockerMask => m_BlockerMask;
		public float SurfaceOffset => m_SurfaceOffset;
		public bool AlignToSurfaceNormal => m_AlignToSurfaceNormal;
		public float MaxSlope => m_MaxSlope;

		public SurfaceSettings(LayerMask surfaceMask, LayerMask blockerMask, float surfaceOffset, bool alignToSurfaceNormal, float maxSlope)
		{
			m_SurfaceMask = surfaceMask;
			m_BlockerMask = blockerMask;
			m_SurfaceOffset = surfaceOffset;
			m_AlignToSurfaceNormal = alignToSurfaceNormal;
			m_MaxSlope = Mathf.Clamp(maxSlope, 0f, 90f);
		}

		/// <summary> Lands on everything, blocks on nothing, any slope. </summary>
		public static SurfaceSettings Default => new SurfaceSettings(~0, 0, 0f, false, 90f);
	}
}
