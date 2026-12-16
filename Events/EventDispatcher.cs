using System;
using System.Collections.Generic;
using UnityEngine;

namespace GrygTools.Utils.Events
{
	public static class EventDispatcher
	{
		// Clear callbacks for every event channel that has been used, so static state
		// can be reset when entering play mode with domain reload disabled.
		private static readonly List<Action> s_ChannelClearers = new List<Action>();

		// One receiver list per event type, resolved at compile time: no dictionary lookups or casts.
		private static class Channel<T> where T : AEvent
		{
			public static readonly List<IEventReceiver<T>> Receivers = new List<IEventReceiver<T>>();

			// Reusable snapshot lists. A stack (rather than a single list) so nested
			// dispatches of the same event type each get their own snapshot.
			public static readonly Stack<List<IEventReceiver<T>>> SnapshotPool = new Stack<List<IEventReceiver<T>>>();

			static Channel()
			{
				s_ChannelClearers.Add(Receivers.Clear);
			}
		}

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetStaticState()
		{
			foreach (var clear in s_ChannelClearers)
			{
				clear();
			}
		}

		public static void RegisterReceiver<T>(IEventReceiver<T> receiver) where T : AEvent
		{
#if EVENTDISPATCH_DEBUG
			Debug.Log("Registering receiver: " + receiver);
#endif

			var receivers = Channel<T>.Receivers;
			if (receivers.Contains(receiver))
			{
				Debug.LogWarning($"[EventDispatcher] {receiver} is already registered for {typeof(T).Name}");
				return;
			}

			receivers.Add(receiver);
		}

		public static void UnregisterReceiver<T>(IEventReceiver<T> receiver) where T : AEvent
		{
#if EVENTDISPATCH_DEBUG
			Debug.Log("Unregistering receiver: " + receiver);
#endif

			Channel<T>.Receivers.Remove(receiver);
		}

		public static void DispatchEvent<T>(T e) where T : AEvent
		{
#if EVENTDISPATCH_DEBUG
			Debug.Log("Dispatching event: " + e);
#endif

			var receivers = Channel<T>.Receivers;
			if (receivers.Count == 0)
			{
				return;
			}

			// Iterate a pooled snapshot so receivers can safely register/unregister
			// (or dispatch further events) while handling this one.
			var pool = Channel<T>.SnapshotPool;
			var snapshot = pool.Count > 0 ? pool.Pop() : new List<IEventReceiver<T>>();
			snapshot.AddRange(receivers);

			try
			{
				foreach (var receiver in snapshot)
				{
					// Skip receivers unregistered earlier in this same dispatch.
					if (!receivers.Contains(receiver))
					{
						continue;
					}

					try
					{
						receiver.OnEventReceived(e);
					}
					catch (Exception ex)
					{
						Debug.LogException(ex);
					}
				}
			}
			finally
			{
				snapshot.Clear();
				pool.Push(snapshot);
			}
		}
	}
}
