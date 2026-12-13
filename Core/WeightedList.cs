using GrygTools.Utils.Attributes;
using GrygTools.Utils.Extensions;
using System;
using System.Collections;
using System.Collections.Generic;
using UnityEngine;
using Random = UnityEngine.Random;

namespace GrygTools.Utils.Core
{
	[Serializable]
	public class WeightedListEntry<T>
	{
		[HideInInspector]
		public string name = "Weighted Entry";

		[Min(0)]
		public uint Weight;
		public T Contents;

		public WeightedListEntry(uint weight, T contents)
		{
			this.Weight = weight;
			this.Contents = contents;
		}
	}

	/// <summary>
	/// List of entries picked at random in proportion to their weight. Entries with a weight of 0 are never picked by the
	/// weighted methods. Every random method has an overload taking a System.Random for seeded, reproducible results.
	/// Without one, RandomUnweightedValue() uses the shared RandomIEnumerableExtensions instance and the rest use UnityEngine.Random.
	/// </summary>
	[Serializable]
	public class WeightedList<T> : IEnumerable<T>, ISerializationCallbackReceiver
	{
		[HideInInspector]
		public string name = $"Weighted {typeof(T).Name}";

		[ReadOnly]
		[SerializeField]
		private uint m_TotalWeight = 0;

		[SerializeField]
		private List<WeightedListEntry<T>> m_Entries = new();

		private bool m_Initialized = false;
		public int Count => m_Entries.Count;
		public bool IsEmpty => m_Entries.Count <= 0;

		public uint TotalWeight
		{
			get
			{
				EnsureTallied();
				return m_TotalWeight;
			}
		}

		public T this[int index] => m_Entries[index].Contents;

		public uint GetWeight(int index) => m_Entries[index].Weight;

		public void Add(uint weight, T content)
		{
			m_TotalWeight += weight;
			m_Entries.Add(new WeightedListEntry<T>(weight, content));
		}

		public void Combine(WeightedList<T> otherList)
		{
			m_TotalWeight += otherList.TotalWeight;
			m_Entries.AddRange(otherList.m_Entries);
		}

		public void RemoveAtIndex(int index)
		{
			if (index < 0 || index >= m_Entries.Count)
			{
				throw new ArgumentOutOfRangeException(nameof(index), $"Index {index} out of bounds");
			}
			m_TotalWeight -= m_Entries[index].Weight;
			m_Entries.RemoveAt(index);
		}

		public void RemoveRange(int index, int count)
		{
			if (index < 0 || count < 0 || index + count > m_Entries.Count)
			{
				throw new ArgumentOutOfRangeException(nameof(count), $"Range {index} to {index + count} out of bounds");
			}
			for (int i = index; i < index + count; i++)
			{
				m_TotalWeight -= m_Entries[i].Weight;
			}
			m_Entries.RemoveRange(index, count);
		}

		public void Clear()
		{
			m_Entries.Clear();
			m_TotalWeight = 0;
		}

#region Unweighted

		public T RandomUnweightedValue()
		{
			if (m_Entries.Count <= 0)
			{
				throw new InvalidOperationException("Weighted List is empty, unable to get random entry");
			}
			return m_Entries.RandomValue().Contents;
		}

		public T RandomUnweightedValue(System.Random rng)
		{
			if (m_Entries.Count <= 0)
			{
				throw new InvalidOperationException("Weighted List is empty, unable to get random entry");
			}
			return m_Entries.RandomValue(rng).Contents;
		}

		public bool TryRandomUnweightedValue(Predicate<T> predicate, out T value)
		{
			return TryPickUnweighted(null, predicate, out value);
		}

		public bool TryRandomUnweightedValue(System.Random rng, Predicate<T> predicate, out T value)
		{
			return TryPickUnweighted(rng, predicate, out value);
		}

#endregion

#region Weighted

		/// <summary> Weighted random entry. Throws if the list is empty or every weight is 0. </summary>
		public T RandomValue()
		{
			return RandomValue(null);
		}

		/// <summary> Weighted random entry using <paramref name="rng"/>. Throws if the list is empty or every weight is 0. </summary>
		public T RandomValue(System.Random rng)
		{
			if (m_Entries.Count <= 0)
			{
				throw new InvalidOperationException("Weighted List is empty, unable to get random entry");
			}
			if (!TryPickWeighted(rng, null, out T value))
			{
				throw new InvalidOperationException("Weighted List has no entries with a weight above 0");
			}
			return value;
		}

		/// <summary> Weighted random entry. False if the list is empty or every weight is 0. </summary>
		public bool TryGetRandomValue(out T value)
		{
			return TryPickWeighted(null, null, out value);
		}

		public bool TryGetRandomValue(System.Random rng, out T value)
		{
			return TryPickWeighted(rng, null, out value);
		}

		/// <summary> Weighted random entry among those matching <paramref name="predicate"/>. False if none match or all matches weigh 0. </summary>
		public bool TryGetRandomValue(Predicate<T> predicate, out T value)
		{
			return TryPickWeighted(null, predicate, out value);
		}

		public bool TryGetRandomValue(System.Random rng, Predicate<T> predicate, out T value)
		{
			return TryPickWeighted(rng, predicate, out value);
		}

#endregion

		public IEnumerator<T> GetEnumerator()
		{
			foreach (var item in m_Entries)
			{
				yield return item.Contents;
			}
		}
		IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();

		/// <summary> Weighted pick among entries matching the predicate. A null rng uses UnityEngine.Random. </summary>
		private bool TryPickWeighted(System.Random rng, Predicate<T> predicate, out T value)
		{
			value = default(T);
			uint total = 0;
			if (predicate == null)
			{
				total = TotalWeight;
			}
			else
			{
				for (int i = 0; i < m_Entries.Count; i++)
				{
					if (predicate(m_Entries[i].Contents))
					{
						total += m_Entries[i].Weight;
					}
				}
			}

			if (total == 0)
			{
				return false;
			}

			int range = total > int.MaxValue ? int.MaxValue : (int)total;
			uint target = (uint)(rng == null ? Random.Range(0, range) : rng.Next(range));
			uint runningWeight = 0;
			for (int i = 0; i < m_Entries.Count; i++)
			{
				WeightedListEntry<T> entry = m_Entries[i];
				if (entry.Weight == 0 || (predicate != null && !predicate(entry.Contents)))
				{
					continue;
				}

				runningWeight += entry.Weight;
				if (target < runningWeight)
				{
					value = entry.Contents;
					return true;
				}
			}
			return false;
		}

		/// <summary> Uniform pick among entries matching the predicate. A null rng uses UnityEngine.Random. </summary>
		private bool TryPickUnweighted(System.Random rng, Predicate<T> predicate, out T value)
		{
			value = default(T);
			int matchCount = 0;
			for (int i = 0; i < m_Entries.Count; i++)
			{
				if (predicate == null || predicate(m_Entries[i].Contents))
				{
					matchCount++;
				}
			}

			if (matchCount == 0)
			{
				return false;
			}

			int target = rng == null ? Random.Range(0, matchCount) : rng.Next(matchCount);
			for (int i = 0; i < m_Entries.Count; i++)
			{
				if (predicate != null && !predicate(m_Entries[i].Contents))
				{
					continue;
				}

				if (target == 0)
				{
					value = m_Entries[i].Contents;
					return true;
				}
				target--;
			}
			return false;
		}

		private void EnsureTallied()
		{
			if (!m_Initialized)
			{
				TallyWeight();
				m_Initialized = true;
			}
		}

		private void TallyWeight()
		{
			m_TotalWeight = 0;
			foreach (WeightedListEntry<T> entry in m_Entries)
			{
				m_TotalWeight += entry.Weight;
			}
		}

		public void OnBeforeSerialize() {}

		public void OnAfterDeserialize()
		{
			m_Initialized = false;
			TallyWeight();
		}
	}
}
