using System.Collections.Generic;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace GrygTools.Utils.Extensions
{
	public static class TerrainExtensions
	{
		/// <summary>
		/// A terrain's splat weights and the diffuse texture of each layer, read once and reused.
		/// </summary>
		private class AlphamapCache
		{
			/// <summary>
			/// Indexed [z, x, layer], as TerrainData.GetAlphamaps returns it.
			/// </summary>
			public float[,,] Alphamaps;
			public Texture2D[] LayerTextures;
		}

		private static readonly Dictionary<TerrainData, AlphamapCache> s_Caches = new Dictionary<TerrainData, AlphamapCache>();
		private static bool s_IsListening;

		/// <summary>
		/// Returns the diffuse texture of the terrain layer with the most weight at a world position,
		/// or null if nothing is painted there. Positions off the terrain use the nearest edge.
		/// The terrain's alphamap is cached on first use and rebuilt after it is painted.
		/// </summary>
		public static Texture2D GetDominantTerrainTexture(this Terrain terrain, Vector3 pos)
		{
			if (terrain == null)
			{
				return null;
			}

			TerrainData tData = terrain.terrainData;
			if (tData == null)
			{
				return null;
			}

			AlphamapCache cache = GetCache(tData);
			float[,,] alphamaps = cache.Alphamaps;
			int height = alphamaps.GetLength(0);
			int width = alphamaps.GetLength(1);
			int layerCount = alphamaps.GetLength(2);
			if (width == 0 || height == 0 || layerCount == 0)
			{
				return null;
			}

			Vector3 terrainPos = terrain.transform.position;
			Vector3 size = tData.size;
			int mapX = Mathf.Clamp(Mathf.FloorToInt((pos.x - terrainPos.x) / size.x * width), 0, width - 1);
			int mapZ = Mathf.Clamp(Mathf.FloorToInt((pos.z - terrainPos.z) / size.z * height), 0, height - 1);

			int dominantLayer = -1;
			float maxWeight = 0f;
			for (int i = 0; i < layerCount; i++)
			{
				float weight = alphamaps[mapZ, mapX, i];
				if (weight > maxWeight)
				{
					maxWeight = weight;
					dominantLayer = i;
				}
			}

			if (dominantLayer < 0 || dominantLayer >= cache.LayerTextures.Length)
			{
				return null;
			}
			return cache.LayerTextures[dominantLayer];
		}

		/// <summary>
		/// Clears every cached alphamap. Painting invalidates the cache automatically; call this after
		/// changing a terrain's layers at runtime, which raises no callback.
		/// </summary>
		public static void ClearTerrainCache()
		{
			s_Caches.Clear();
		}

		private static AlphamapCache GetCache(TerrainData tData)
		{
			EnsureListening();
			if (!s_Caches.TryGetValue(tData, out AlphamapCache cache))
			{
				cache = BuildCache(tData);
				s_Caches[tData] = cache;
			}
			return cache;
		}

		private static AlphamapCache BuildCache(TerrainData tData)
		{
			// terrainLayers returns a new copy on every read, so read it once.
			TerrainLayer[] layers = tData.terrainLayers;
			int layerCount = layers != null ? layers.Length : 0;
			Texture2D[] layerTextures = new Texture2D[layerCount];
			for (int i = 0; i < layerCount; i++)
			{
				layerTextures[i] = layers[i] != null ? layers[i].diffuseTexture : null;
			}

			return new AlphamapCache
			{
				Alphamaps = tData.GetAlphamaps(0, 0, tData.alphamapWidth, tData.alphamapHeight),
				LayerTextures = layerTextures
			};
		}

		private static void EnsureListening()
		{
			if (s_IsListening)
			{
				return;
			}
			TerrainCallbacks.textureChanged += OnTerrainTextureChanged;
			SceneManager.sceneUnloaded += OnSceneUnloaded;
			s_IsListening = true;
		}

		private static void OnTerrainTextureChanged(Terrain terrain, string textureName, RectInt texelRegion, bool synched)
		{
			// GPU painting can report before the CPU copy is synced; a later synched call clears it again.
			if (terrain != null && textureName == TerrainData.AlphamapTextureName)
			{
				s_Caches.Remove(terrain.terrainData);
			}
		}

		private static void OnSceneUnloaded(Scene scene)
		{
			// Drop terrains that may have gone with the scene; the rest rebuild on their next lookup.
			s_Caches.Clear();
		}

		// With domain reload disabled, statics survive between play sessions.
		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStatics()
		{
			s_Caches.Clear();
		}
	}
}
