using System.Text.Json;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;

const int cancelCountBeforeAllowing = 100;
const int hangDetectionMilliseconds = 3000;
const int hangDetectionMinimumEvents = 10_000;

var leg = args.Length > 0 ? args[0] : "bug";
var scenario = args.Length > 1 ? args[1] : "pop";
if (leg is not ("bug" or "control") || scenario is not ("pop" or "goto-dotdot" or "hang"))
{
	Console.Error.WriteLine("usage: dotnet run -- [bug|control] [pop|goto-dotdot|hang]");
	return 2;
}

DispatcherProvider.SetCurrent(new InlineDispatcherProvider());

var app = new ShellApp();
var shell = new Shell();
shell.Items.Add(new ContentPage());
app.ShellToShow = shell;
var window = (Window)((IApplication)app).CreateWindow(null);
((IWindow)window).Activated();

if (leg is "bug")
{
	await shell.Navigation.PushAsync(new ContentPage());
}
await shell.Navigation.PushModalAsync(new ContentPage());

var modalPoppingCount = 0;
var stopCanceling = false;
window.ModalPopping += (_, e) =>
{
	var count = Interlocked.Increment(ref modalPoppingCount);
	e.Cancel = !stopCanceling && (scenario is "hang" || count <= cancelCountBeforeAllowing);
};

string observed;
bool passed;
string expected;

if (scenario is "hang")
{
	var popTask = Task.Run(PopAsync);
	var stopwatch = System.Diagnostics.Stopwatch.StartNew();
	while (!popTask.IsCompleted && stopwatch.ElapsedMilliseconds < hangDetectionMilliseconds)
	{
		await Task.Delay(100);
	}

	var stalled = !popTask.IsCompleted;
	var eventsWhileStalled = Volatile.Read(ref modalPoppingCount);
	stopCanceling = true;
	await popTask.WaitAsync(TimeSpan.FromSeconds(30));

	observed = $"stalled={stalled} modalPoppingAfter{hangDetectionMilliseconds}ms={eventsWhileStalled} modal={shell.Navigation.ModalStack.Count}";
	expected = leg is "bug"
		? $"PopModalAsync never returns while the handler cancels: stalled=True and more than {hangDetectionMinimumEvents} ModalPopping events"
		: "PopModalAsync returns after one canceled ModalPopping: stalled=False modalPopping=1 modal=1";
	passed = leg is "bug"
		? stalled && eventsWhileStalled > hangDetectionMinimumEvents
		: !stalled && eventsWhileStalled == 1 && shell.Navigation.ModalStack.Count == 1;
}
else
{
	await PopAsync();
	var stackAfter = shell.Navigation.ModalStack.Count;
	observed = $"modalPopping={modalPoppingCount} modal={stackAfter}";
	expected = leg is "bug"
		? $"one pop request raises ModalPopping {cancelCountBeforeAllowing + 1} times (retried until the handler stops canceling), then pops: modalPopping={cancelCountBeforeAllowing + 1} modal=0"
		: "one pop request raises ModalPopping once and the cancel is honored: modalPopping=1 modal=1";
	passed = leg is "bug"
		? modalPoppingCount == cancelCountBeforeAllowing + 1 && stackAfter == 0
		: modalPoppingCount == 1 && stackAfter == 1;
}

Directory.CreateDirectory("results");
File.WriteAllText(Path.Combine("results", $"results-{scenario}-{leg}.json"),
	JsonSerializer.Serialize(new { scenario, leg, expected, observed, passed }));
var controlsVersion = typeof(Shell).Assembly.GetCustomAttributes(typeof(System.Reflection.AssemblyInformationalVersionAttribute), false)
	.Cast<System.Reflection.AssemblyInformationalVersionAttribute>().FirstOrDefault()?.InformationalVersion;
Console.WriteLine($"REPRO-RESULT scenario={scenario} leg={leg} passed={passed} observed={observed} controls={controlsVersion} runtime={System.Runtime.InteropServices.RuntimeInformation.FrameworkDescription}");
return passed ? 0 : 1;

Task PopAsync() => scenario is "goto-dotdot"
	? shell.GoToAsync("..")
	: shell.Navigation.PopModalAsync();

sealed class ShellApp : Application
{
	public Shell? ShellToShow { get; set; }

	protected override Window CreateWindow(IActivationState? activationState) => new(ShellToShow!);
}

sealed class InlineDispatcherProvider : IDispatcherProvider
{
	readonly InlineDispatcher dispatcher = new();
	public IDispatcher? GetForCurrentThread() => dispatcher;
}

sealed class InlineDispatcher : IDispatcher
{
	public bool IsDispatchRequired => false;
	public bool Dispatch(Action action) { action(); return true; }
	public bool DispatchDelayed(TimeSpan delay, Action action) => throw new NotSupportedException();
	public IDispatcherTimer CreateTimer() => throw new NotSupportedException();
}
