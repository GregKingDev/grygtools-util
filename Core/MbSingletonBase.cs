using UnityEngine;

namespace GrygTools.Utils.Core
{
	public abstract class MbSingletonBase : MonoBehaviour
	{
		private static bool s_IsQuitting;

		/// <summary>
		/// True once the application has started quitting (or play mode is exiting in the editor). From then on
		/// MbSingleton.Instance returns null instead of creating a singleton that would outlive shutdown.
		/// In the editor it stays true in edit mode until the next play session, so nothing is created in edit scenes.
		/// </summary>
		public static bool IsQuitting => s_IsQuitting;

		[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.SubsystemRegistration)]
		private static void ResetQuitting()
		{
			// Statics survive between play sessions when domain reload is disabled.
			s_IsQuitting = false;
			Application.quitting -= HandleQuitting;
			Application.quitting += HandleQuitting;
		}

		private static void HandleQuitting()
		{
			s_IsQuitting = true;
		}

		private static GameObject singletonRoot;

		protected static GameObject SingletonRoot
		{
			get
			{
				if (singletonRoot == null)
				{
					singletonRoot = GameObject.Find("MBSingletons");
					if(singletonRoot == null)
					{
						singletonRoot = new GameObject("MBSingletons");
					}
					DontDestroyOnLoad(singletonRoot);
				}

				return singletonRoot;
			}
		}
	}
}