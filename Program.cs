using System.Text.Json;
using Microsoft.Maui;
using Microsoft.Maui.Controls;
using Microsoft.Maui.Dispatching;

const int cancelCountBeforeAllowing = 100;
const int hangDetectionMilliseconds = 3000;
const int hangDetectionMinimumEvents = 10_000;

var leg = args.Length > 0 ? args[0] : "bug";
var scenario = args.Length > 1 ? args[1] : "pop";
if (leg is not ("bug" or "control" or "workaround") || scenario is not ("pop" or "goto-dotdot" or "hang"))
{
	Console.Error.WriteLine("usage: dotnet run -- [bug|control|workaround] [pop|goto-dotdot|hang]");
	return 2;
}

DispatcherProvider.SetCurrent(new InlineDispatcherProvider());

var app = new ShellApp();
var shell = new Shell();
shell.Items.Add(new ContentPage());
app.ShellToShow = shell;
var window = (Window)((IApplication)app).CreateWindow(null);
((IWindow)window).Activated();

if (leg is "bug" or "workaround")
{
	await shell.Navigation.PushAsync(new ContentPage());
}
await shell.Navigation.PushModalAsync(new ContentPage());

var modalPoppingCount = 0;
var stopCanceling = false;
window.ModalPopping += (_, e) =>
{
	var count = Interlocked.Increment(ref modalPoppingCount);
	e.Cancel = !Volatile.Read(ref stopCanceling) && (scenario is "hang" || count <= cancelCountBeforeAllowing);
};

if (leg is "workaround")
{
	shell.Navigating += (_, e) =>
	{
		if (e.CanCancel)
		{
			e.Cancel();
		}
	};
}

string observed;
bool passed;
string expected;

if (scenario is "hang")
{
	var callReturned = false;
	var popTaskSource = new TaskCompletionSource<Task>();
	var callerThread = new Thread(() =>
	{
		var popTask = PopAsync();
		Volatile.Write(ref callReturned, true);
		popTaskSource.SetResult(popTask);
	})
	{ IsBackground = true };
	callerThread.Start();

	var stopwatch = System.Diagnostics.Stopwatch.StartNew();
	while (!Volatile.Read(ref callReturned) && stopwatch.ElapsedMilliseconds < hangDetectionMilliseconds)
	{
		await Task.Delay(100);
	}

	var didCallReturn = Volatile.Read(ref callReturned);
	var eventsWhileWaiting = Volatile.Read(ref modalPoppingCount);
	Volatile.Write(ref stopCanceling, true);
	await popTaskSource.Task.Unwrap().WaitAsync(TimeSpan.FromSeconds(30));

	observed = $"callReturned={didCallReturn} modalPoppingAfter{hangDetectionMilliseconds}ms={eventsWhileWaiting} modal={shell.Navigation.ModalStack.Count}";
	expected = leg switch
	{
		"bug" => $"the PopModalAsync call never returns to its caller while the handler cancels: callReturned=False and more than {hangDetectionMinimumEvents} ModalPopping events",
		"control" => "the call returns after one canceled ModalPopping: callReturned=True modalPopping=1 modal=1",
		_ => "canceling in Shell.Navigating instead: the call returns, ModalPopping never fires: callReturned=True modalPopping=0 modal=1",
	};
	passed = leg switch
	{
		"bug" => !didCallReturn && eventsWhileWaiting > hangDetectionMinimumEvents,
		"control" => didCallReturn && eventsWhileWaiting == 1 && shell.Navigation.ModalStack.Count == 1,
		_ => didCallReturn && eventsWhileWaiting == 0 && shell.Navigation.ModalStack.Count == 1,
	};
}
else
{
	await PopAsync();
	var stackAfter = shell.Navigation.ModalStack.Count;
	observed = $"modalPopping={modalPoppingCount} modal={stackAfter}";
	expected = leg switch
	{
		"bug" => $"one pop request raises ModalPopping {cancelCountBeforeAllowing + 1} times (retried until the handler stops canceling), then pops: modalPopping={cancelCountBeforeAllowing + 1} modal=0",
		"control" => "one pop request raises ModalPopping once and the cancel is honored: modalPopping=1 modal=1",
		_ => "canceling in Shell.Navigating instead: the call returns and ModalPopping never fires: modalPopping=0 modal=1",
	};
	passed = leg switch
	{
		"bug" => modalPoppingCount == cancelCountBeforeAllowing + 1 && stackAfter == 0,
		"control" => modalPoppingCount == 1 && stackAfter == 1,
		_ => modalPoppingCount == 0 && stackAfter == 1,
	};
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

// A console app has no UI thread, and Controls needs a dispatcher to create the Window.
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
