using UnityEngine;
using Random = System.Random;

namespace GrygTools.Utils.Extensions
{
	/// <summary>
	/// UnityEngine.Random style helpers for System.Random, so seeded instances can be used anywhere UnityEngine.Random would be.
	/// </summary>
	public static class SystemRandomExtensions
	{
		/// <summary> Returns a float in [min, max). </summary>
		public static float NextFloat(this Random rng, float min, float max)
		{
			return min + (float)rng.NextDouble() * (max - min);
		}

		/// <summary> Returns a float in [0, 1). </summary>
		public static float NextFloat(this Random rng)
		{
			return (float)rng.NextDouble();
		}

		/// <summary> Returns a uniformly distributed point inside a circle of radius 1. </summary>
		public static Vector2 InsideUnitCircle(this Random rng)
		{
			float angle = rng.NextFloat(0f, Mathf.PI * 2f);
			float radius = Mathf.Sqrt(rng.NextFloat());
			return new Vector2(Mathf.Cos(angle) * radius, Mathf.Sin(angle) * radius);
		}

		/// <summary> Returns a uniformly distributed point inside a sphere of radius 1. </summary>
		public static Vector3 InsideUnitSphere(this Random rng)
		{
			Vector3 point;
			do
			{
				point = new Vector3(rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f), rng.NextFloat(-1f, 1f));
			}
			while (point.sqrMagnitude > 1f);

			return point;
		}

		/// <summary> Returns a rotation around the world up axis with a random angle in [0, 360). </summary>
		public static Quaternion RandomYaw(this Random rng)
		{
			return Quaternion.Euler(0f, rng.NextFloat(0f, 360f), 0f);
		}
	}
}
