namespace GrygTools.Utils.Events
{
    public abstract class AEvent
    {
        public override string ToString()
        {
            return $"[{GetType().Name}]";
        }
    }   
}
