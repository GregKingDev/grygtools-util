using UnityEngine;

namespace GrygTools.Utils.Attributes
{
	public class ReadOnlyAttribute : PropertyAttribute
	{
		public ReadOnlyAttribute() : base(applyToCollection: true)
		{
		}
	}
}