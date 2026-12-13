using System;
using UnityEngine;

namespace GrygTools.Utils.Placement
{
	public enum ScatterShape
	{
		Radius,
		Box
	}

	public enum RadiusAxes
	{
		XZ,
		XY,
		YZ,
		XYZ
	}

	/// <summary>
	/// Shape and size of an area that points are scattered in. Offsets produced from it are local to the area's center.
	/// </summary>
	[Serializable]
	public struct ScatterArea
	{
		[SerializeField]
		private ScatterShape m_Shape;

		[SerializeField]
		private RadiusAxes m_Axes;

		[SerializeField]
		[Min(0f)]
		private float m_Radius;

		[Tooltip("Vertical range searched for surfaces when the shape is a flat XZ radius. Box shapes use Size.y, other radius shapes use the radius.")]
		[SerializeField]
		[Min(0f)]
		private float m_Height;

		[SerializeField]
		private Vector3 m_Size;

		public ScatterShape Shape => m_Shape;
		public RadiusAxes Axes => m_Axes;
		public float Radius => m_Radius;
		public float Height => m_Height;
		public Vector3 Size => m_Size;

		/// <summary> Half of the vertical range the area covers. Used as the search range when dropping onto surfaces. </summary>
		public float HalfHeight
		{
			get
			{
				if (m_Shape == ScatterShape.Box)
				{
					return m_Size.y * 0.5f;
				}
				return m_Axes == RadiusAxes.XZ ? m_Height * 0.5f : m_Radius;
			}
		}

		public ScatterArea(ScatterShape shape, RadiusAxes axes, float radius, float height, Vector3 size)
		{
			m_Shape = shape;
			m_Axes = axes;
			m_Radius = Mathf.Max(0f, radius);
			m_Height = Mathf.Max(0f, height);
			m_Size = Vector3.Max(Vector3.zero, size);
		}

		public static ScatterArea Box(Vector3 size)
		{
			return new ScatterArea(ScatterShape.Box, RadiusAxes.XZ, 0f, 0f, size);
		}

		/// <summary> A flat circle on the XZ plane. Height is the vertical range searched for surfaces. </summary>
		public static ScatterArea Disc(float radius, float height)
		{
			return new ScatterArea(ScatterShape.Radius, RadiusAxes.XZ, radius, height, Vector3.zero);
		}
	}
}
