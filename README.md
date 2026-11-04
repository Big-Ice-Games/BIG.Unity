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
* Unplugged device → falls back to the system default without overwriting the player's choice.
* `GetLevel()` — 0..1 input level (dB scale) for UI meters; `AudioLevel` has the same helpers for any `AudioSource`.

Related packages
---
- **BIG.Unity.EditorTools** — editor tooling (requires BIG.Unity and Odin Inspector) [TBA].
- **BIG.Unity.Sonity** — audio integration (requires BIG.Unity, BIG.Unity.EditorTools and Sonity) [TBA].

Install packages in the order listed above. Paid third-party assets (Odin Inspector, Sonity) are never redistributed — you need to own and import them yourself; each package verifies its dependencies on load and reports exactly what is missing.

License
---
MIT — see [LICENSE.md](LICENSE.md). Redistributed third-party libraries (Autofac — MIT) are covered in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).
