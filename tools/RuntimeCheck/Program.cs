using System;
using System.IO;
using CUNeural.Navigator;
using CUNeural.Navigator.Core;
using CUNeural.Runtime.Input;
using CUNeural.Runtime.Observation;

var runtime = new ArbitrationRuntime();
var state = new GameSnapshot { Valid = true, Alive = true, Conscious = true, Standing = true };
var player = new PlayerActivity();
bool route = true;
var client = new NavigationClient(() => route ? new Keys { Right = true, Jump = true } : Keys.None,
    () => route = false);
runtime.Register(client);
Keys Step() => client.Resolve(runtime.Step(state, player));
void Check(bool ok, string name)
{
    if (!ok) throw new Exception(name);
    Console.WriteLine("PASS " + name);
}
Check(Step().Jump, "deterministic request");
runtime.Arbiter.Submit(new InputRequest("fall", InputPriority.Survival, InputChannel.MoveY, 1, default, "catch"));
var rescue = Step();
Check(!rescue.Jump && !rescue.Right && rescue.Up && !route, "survival preempts whole route");
route = true;
state.HasFocus = false;
Check(!Step().Any && !route, "focus release");
state.HasFocus = true;
Check(!Step().Any, "no resume");
route = true;
player[InputChannel.Jump] = true;
Check(!Step().Any && !route, "manual takeover");
player.Clear();
state.UnscaledTime = 2;
route = true;
Check(Step().Right, "new route");
runtime.EmergencyStop.Engage(2, "test");
Check(!Step().Any && !route, "latched stop");
Check(runtime.Unregister(client), "unregister");
var log = Path.GetTempFileName();
try
{
    var reader = new LogReader();
    int lines = 0;
    File.WriteAllText(log, "[Info :Other] input hidden\n[Info :CUNeural Assist] focus=False\n[Info :CUNeural Navigator] navigation ");
    reader.Poll(log, _ => lines++);
    Check(lines == 1, "source isolation and partial log");
    File.AppendAllText(log, "end=Arrived\n");
    reader.Poll(log, _ => lines++);
    reader.Poll(log, _ => lines++);
    Check(lines == 2, "no duplicate events");
    File.WriteAllText(log, "[Info :CUNeural Navigator] safety F10=True\n");
    reader.Poll(log, _ => lines++);
    Check(lines == 3, "log truncation");
}
finally { File.Delete(log); }
