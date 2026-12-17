namespace CUNeural.Navigator.Core
{
    // Multiple game reads in one frame must see a stable key-down edge.
    // A safety stop takes effect even between those reads.
    public sealed class InputFrames
    {
        int frame = -1;
        public Keys Previous { get; private set; }
        public Keys Current { get; private set; }

        public void Sample(int number, Keys keys)
        {
            if (frame == number) return;
            frame = number;
            Previous = Current;
            Current = keys;
        }

        public void Release(int number)
        {
            Sample(number, Keys.None);
            if (Current.Any) Previous = Current;
            Current = Keys.None;
        }
    }
}
