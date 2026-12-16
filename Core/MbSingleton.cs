using UnityEngine;
namespace GrygTools.Utils.Core
{
    [DisallowMultipleComponent]
    public abstract class MbSingleton<T> : MbSingletonBase where T : MonoBehaviour
    {
        /// <summary>
        /// The singleton, created on first use. Null while the application is quitting (see IsQuitting).
        /// </summary>
        public static T Instance
        {
            get
            {
                if (instance == null)
                {
                    // A singleton created during shutdown is never cleaned up. Callers check HasInstance in teardown.
                    if (IsQuitting)
                    {
                        return null;
                    }

                    instance = SingletonRoot.GetComponent<T>();

                    if (instance == null)
                    {
                        instance = SingletonRoot.AddComponent<T>();
                    }
                }

                return instance;
            }
        }

        protected static T instance;

        /// <summary>
        /// True once the singleton exists and hasn't been destroyed. Check this during teardown (e.g. OnDestroy),
        /// where Instance would create a new one.
        /// </summary>
        public static bool HasInstance => instance != null;

        protected virtual void Init()
        {
			
        }
		
        private void Awake()
        {
            if (instance == null)
            {
                instance = this.gameObject.GetComponent<T>();
                Init();
                DontDestroyOnLoad(this);
            }
            else
            {
                Destroy(this);
            }
        }
    }
}