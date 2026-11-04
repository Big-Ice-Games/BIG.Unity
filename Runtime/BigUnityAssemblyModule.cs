using System;
using Autofac;
using UnityEngine;

namespace BIG.Unity
{
    /// <summary>
    /// Base assembly module of the BIG.Unity plugin. Created automatically in Resources/Modules by <see cref="GameInitializer"/>.
    /// Registers plugin dependencies that on Editor/Standalone come from the standalone [Register] scan —
    /// on mobile (IL2CPP) that scan is compiled out, so this module is the only registration source there.
    /// Registrations are guarded with IfNotRegistered, so on desktop they never duplicate the standalone ones.
    /// </summary>
    [CreateAssetMenu(fileName = "BigUnityAssemblyModule", menuName = "BIG/BigUnityAssemblyModule")]
    public sealed class BigUnityAssemblyModule : ScriptableObject, IAssemblyModule
    {
        public int Priority => 9999;

        public void Register(ContainerBuilder containerBuilder)
        {
            containerBuilder.Register(c => new MainThreadActionsQueue())
                .As<MainThreadActionsQueue>()
                .As<IDisposable>()
                .Keyed<object>(typeof(MainThreadActionsQueue).FullName)
                .SingleInstance()
                .IfNotRegistered(typeof(MainThreadActionsQueue));

            containerBuilder.Register(c => new UserData())
                .As<UserData>()
                .As<IUserData>()
                .Keyed<object>(typeof(UserData).FullName)
                .Keyed<object>(typeof(IUserData).FullName)
                .IfNotRegistered(typeof(IUserData));

            containerBuilder.Register(c => new MicrophoneInput(c.Resolve<IUserData>()))
                .As<MicrophoneInput>()
                .As<IDisposable>()
                .Keyed<object>(typeof(MicrophoneInput).FullName)
                .SingleInstance()
                .IfNotRegistered(typeof(MicrophoneInput));
        }
    }
}
