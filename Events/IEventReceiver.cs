namespace GrygTools.Utils.Events
{
    public interface IEventReceiver<T> where T : AEvent
    {
        public void OnEventReceived(T e);
    }
}