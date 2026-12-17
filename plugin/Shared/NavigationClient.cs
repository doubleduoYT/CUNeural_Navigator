using System;
using CUNeural.Navigator.Core;
using CUNeural.Runtime.Input;
using CUNeural.Runtime.Observation;
using CUNeural.Runtime.Safety;

namespace CUNeural.Navigator
{
    // Assist owns observation and Step. The navigator never drives a second Step.
    public sealed class NavigationClient : IInputClient
    {
        readonly Func<Keys> read;
        readonly Action stop;
        public NavigationClient(Func<Keys> read, Action stop)
        {
            this.read = read;
            this.stop = stop;
        }
        public string ClientId => "cuneural_navigator";
        public InhibitReason ClientInhibit => InhibitReason.None;
        public void Suspend() => stop();

        public ClientTickResult Tick(GameSnapshot state, InputArbiter arbiter, double now)
        {
            if (!state.Conscious || state.GameplayUiOpen || state.Minigame.Active ||
                arbiter.IsLocked(InputChannel.MoveX, now) || arbiter.IsLocked(InputChannel.MoveY, now) ||
                arbiter.IsLocked(InputChannel.Jump, now))
            {
                Suspend();
                return ClientTickResult.Ok;
            }
            var k = read();
            Submit(arbiter, InputChannel.MoveX, k.Mx);
            Submit(arbiter, InputChannel.MoveY, k.My);
            Submit(arbiter, InputChannel.Jump, k.Jump ? 1 : 0);
            return ClientTickResult.Ok;
        }

        void Submit(InputArbiter arbiter, InputChannel channel, int value)
        {
            if (value != 0)
                arbiter.Submit(new InputRequest(ClientId, InputPriority.Navigation, channel, value, default, "route"));
        }

        public Keys Resolve(RuntimeFrame frame)
        {
            if (frame.Inhibited) return Keys.None;
            var x = frame.Outputs[(int)InputChannel.MoveX];
            var y = frame.Outputs[(int)InputChannel.MoveY];
            var jump = frame.Outputs[(int)InputChannel.Jump];
            // A rescue owns the whole movement, including any concurrent route jump.
            bool rescue = (x.Active && x.Priority == InputPriority.Survival) ||
                          (y.Active && y.Priority == InputPriority.Survival);
            if (rescue) stop();
            bool allowX = x.Active && (!rescue || x.Priority == InputPriority.Survival);
            bool allowY = y.Active && (!rescue || y.Priority == InputPriority.Survival);
            return new Keys(allowX && x.Value < 0, allowX && x.Value > 0,
                allowY && y.Value > 0, allowY && y.Value < 0,
                jump.Pressed && (!rescue || jump.Priority == InputPriority.Survival));
        }
    }
}
