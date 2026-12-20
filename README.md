# BIG.Unity

Base Unity plugin of the BIG ecosystem, built on top of the engine-independent [BIG](https://github.com/Big-Ice-Games/BIG) library (shipped inside as `BIG.dll`).

It wires BIG into Unity: automatic DI bootstrap, a base behaviour with dependency injection and event subscriptions, Unity logger, main-thread actions executor and an extendable editor toolbar.

## Table of Contents
- [Installation](#installation)
- [Game Initialization](#game-initialization)
- [BaseBehaviour](#basebehaviour)
- [Events](#events)
- [Assembly Modules](#assembly-modules)
- [Toolbar](#toolbar)
- [Microphone](#microphone)
- [Performance capture](#performance-capture)
- [Related packages](#related-packages)
- [License](#license)

Installation
---
Go to Window > Package Manager > Click plus `+` sign button in the left upper corner and select `Install package from git URL`:

```
https://github.com/Big-Ice-Games/BIG.Unity.git
```

Dependencies (`com.unity.nuget.newtonsoft-json`) are resolved automatically by UPM. `BIG.dll` and `Autofac.dll` ship inside the package.

Game Initialization
---
The best way to start is to just run the project for the first time. [`GameInitializer`](Runtime/GameInitializer.cs) accomplishes a couple of easy steps automatically (via `RuntimeInitializeOnLoadMethod`, before the first scene loads):

* Clear all static metadata caches (`Cache.Clear()`) and reset event state (`Events.Clear()`) — essential when domain reload is disabled in the editor.
* Assert project structure: `Assets/Resources` and `Assets/Resources/Modules` folders.
* Create [`Settings`](Runtime/Settings.cs) asset at `Assets/Resources/Settings.asset`.
* Create [`BigUnityAssemblyModule`](Runtime/BigUnityAssemblyModule.cs) asset at `Assets/Resources/Modules/`.
* Register [`UnityLogger`](Runtime/UnityLogger.cs).
* Register all `IAssemblyModule` assets placed in `Assets/Resources/Modules/` (HIGHER priority registers EARLIER).
* Register all `[Register]`-decorated classes from your project. **[ONLY FOR EDITOR/STANDALONE BUILDS]** — reflection-based registration does not work on mobile IL2CPP; on those platforms every dependency must come from an assembly module.
* Spawn the `[BIG]` game object with [`MainThreadActionsExecutor`](Runtime/MainThreadActionsExecutor.cs) and DontDestroyOnLoad.

Based on that flow you can define your own registered types and assembly modules.

BaseBehaviour
---
Derive from [`BaseBehaviour`](Runtime/BaseBehaviour.cs) to get dependency injection and event subscriptions for free:

```csharp
public class Entity : BaseBehaviour
{
    /// <summary>
    /// Will be available after Awake function.
    /// </summary>
    [Inject] private MainThreadActionsQueue _mainThreadActionsQueue;
}
```

Or wire it manually on any MonoBehaviour:

```csharp
public class ExampleClass : MonoBehaviour
{
    [Inject] private MainThreadActionsQueue _mainThreadActionsQueue;

    private void Awake()
    {
        this.ResolveMyDependencies(); // Handle [Inject] attributes.
    }

    private void OnEnable() => this.Subscribe();     // Handle [Subscribe] attributes.
    private void OnDisable() => this.Unsubscribe();  // Handle [Subscribe] attributes.
}
```

Reflection metadata is cached per type, so pooled objects enable/disable cheaply.

Events
---
Struct-based event bus from BIG. Convention: **HIGHER priority executes EARLIER, default is 0.**

```csharp
public readonly struct EventDataExample
{
    public EventDataExample(Transform referenceTypeExample, int valueTypeExample)
    {
        ReferenceTypeExample = referenceTypeExample;
        ValueTypeExample = valueTypeExample;
    }

    public readonly Transform ReferenceTypeExample;
    public readonly int ValueTypeExample;
}

public class EventPublisher : BaseBehaviour
{
    private void Update()
    {
        RaiseEvent(new EventDataExample(transform, 44));
    }
}

public class EventSubscriber : BaseBehaviour
{
    [Subscribe]
    private void OnEventDataExample(EventDataExample e)
    {
        this.Log(e.ValueTypeExample.ToString());
    }
}
```

Assembly Modules
---
Assembly modules are ScriptableObjects implementing `IAssemblyModule`, placed in `Assets/Resources/Modules/`. They are the platform-independent way to register dependencies (and the ONLY way on mobile):

```csharp
[CreateAssetMenu(fileName = "MyGameModule", menuName = "MyGame/Module")]
public sealed class MyGameModule : ScriptableObject, IAssemblyModule
{
    public int Priority => 0;

    public void Register(ContainerBuilder containerBuilder)
    {
        containerBuilder.Register(c => new MyService())
            .As<IMyService>()
            .Keyed<object>(typeof(MyService).FullName) // Required for [Inject] field injection.
            .SingleInstance();
    }
}
```

See [`BigUnityAssemblyModule`](Runtime/BigUnityAssemblyModule.cs) for the base example (including the `IfNotRegistered` guard that avoids duplicating standalone registrations on desktop).

Toolbar
---
Extendable main toolbar elements — see [`ScenesDropdownToolbar`](Editor/Toolbar/ToolbarElements/ScenesDropdownToolbar.cs) (quick active-scene switcher) as an example to build your own.

Microphone
---
[`MicrophoneInput`](Runtime/Audio/MicrophoneInput.cs) is the single owner of the microphone device (Unity can record a
device only once at a time, so nothing else should call `Microphone.Start`). Every consumer — voice chat, a settings
level meter — opens its own reader:

```csharp
public class VoiceCapture : BaseBehaviour
{
    [Inject] private MicrophoneInput _microphone;
    private MicrophoneReader _reader;
    private float[] _frame;

    protected override void OnEnable() { base.OnEnable(); _reader = _microphone.OpenReader(); }
    protected override void OnDisable() { _reader.Dispose(); base.OnDisable(); }

    private void Update()
    {
        if (_microphone.SampleRate == 0) return;
        if (_frame == null || _frame.Length != _microphone.SampleRate / 50)
            _frame = new float[_microphone.SampleRate / 50]; // 20 ms

        while (_reader.TryRead(_frame))
            if (_microphone.IsTransmitting) Send(_frame);
    }
}
```

* Records only while at least one reader is open and the mode is not `Off`.
* `Mode` — `Open` / `PushToTalk` / `Off`; set `PushToTalkPressed` from your input.
* `Device`, `Mode` and `Gain` persist through `IUserData` (`Keys.Microphone.*` after **BIG > Generate User Keys**).
* `GetLevel()` — 0..1 input level (dB scale) for UI meters; `AudioLevel` has the same helpers for any `AudioSource`.
* A device that is "recording" but delivers no samples for 1.5 s is reopened automatically.

**Device choice — Auto (default, `AUTO_DEVICE`)** picks the mic most likely to just work and always opens a concrete
device (`RecordingDevice`, with the reason in `AutoReason`):
1. the mic of the same physical device the game plays on (headset output → its mic, matched by Windows' ContainerId);
2. Windows' default *communications* mic (what Discord/Teams use);
3. Windows' default mic; 4. the first device.

It re-checks every few seconds and follows output changes (headset plugged in / switched). A device picked by the
player always wins; if it's unplugged, Auto takes over without overwriting the choice.

Why (1): many Bluetooth headphones (speak-to-chat / talk-through, e.g. Sony WH-1000XM) **mute their playback while
you talk** — unless their own mic is in use (call mode). The cost: Bluetooth call mode lowers game audio quality on
many headsets — same as Discord. `SpeakToChatRisk` is true when the game plays on a Bluetooth headset but records
another mic: show a hint in audio settings ("if sound drops while you talk, use the headphones' mic or turn
speak-to-chat off").

**MicrophoneLoopbackTest** — "hear yourself" for audio settings: plays the mic back with a 1 s delay through the same
`MicrophoneInput` (same device, gain, mode). `Toggle()` / `Begin()` / `End()`.

`AudioOutput` (Windows; Unity has no API to read or choose the output device):
* `GetDeviceName()` / `TryGetOutputDevice()` — the device the game's audio actually goes to (the one holding this
  process' audio session, so per-app routing from Windows' volume mixer is reflected), with `ContainerId` and
  `IsBluetooth`;
* `GetInputDevices()`, `GetDefaultInputDeviceName(communications)`;
* `GetUnityConfiguration()` — sample rate, speaker mode, DSP buffer latency;
* `OpenSystemOutputSettings()` — opens Windows' per-app sound settings, where the player picks the game's output
  device (the supported way to "choose output" — Unity can't do it); `CanOpenSystemOutputSettings` for showing the button.

Elsewhere they report "System default" / nothing, and Auto falls back to the first device.

Performance capture
---
`PerformanceCapture.Run()` (namespace `BIG.Unity.Diagnostics`) answers "why is it slow on this machine". It records 3 s as
they are, removes vsync / the frame cap, then runs A/B experiments — each between two baselines, so thermal throttling
doesn't pass for a result — and writes a report to `PerformanceCapture.Folder` (also `LastReport`). BIG.Unity.Networking has
a button for it in the developer overlay.

* Needs no profiler markers: works in release builds. For CPU / GPU times in a build enable *Player Settings > Other
  Settings > Frame Timing Stats*; without them the verdict relies on the resolution test.
* Built in: lights and their shadows, off-screen cameras, realtime reflection probes, UI canvases, every visible shader (up to
  8), the whole world. With URP 17+: render scale, MSAA, shadows, opaque texture, post-processing, each renderer feature.
* The view must stay the same during the capture; the report warns when the camera moved. Savings overlap — don't add them up.
* It says *what* is expensive. For *which script*, use Unity's Profiler with a Development Build.

Your own experiment — change something, return the undo:

```csharp
[RuntimeInitializeOnLoadMethod(RuntimeInitializeLoadType.BeforeSceneLoad)]
private static void Register() => PerformanceExperiments.Register(() => new[]
{
    new PerformanceExperiment("Zombies frozen", () =>
    {
        ZombieDirector.Paused = true;
        return () => ZombieDirector.Paused = false;
    }, hint: "Update distant zombies less often.")
});
```

Related packages
---
- **BIG.Unity.EditorTools** — editor tooling (requires BIG.Unity and Odin Inspector) [TBA].
- **BIG.Unity.Sonity** — audio integration (requires BIG.Unity, BIG.Unity.EditorTools and Sonity) [TBA].

Install packages in the order listed above. Paid third-party assets (Odin Inspector, Sonity) are never redistributed — you need to own and import them yourself; each package verifies its dependencies on load and reports exactly what is missing.

License
---
MIT — see [LICENSE.md](LICENSE.md). Redistributed third-party libraries (Autofac — MIT) are covered in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
