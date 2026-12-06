using System;
using System.IO.Pipes;
using System.Threading;
using UnityEngine;

/// <summary>
/// Diagnostic-only control channel for asking the test Player to quit through Unity's API.
/// The host supplies UNITY_DESKTOP_LAYER_TEST_QUIT_PIPE in the process environment.
/// </summary>
public sealed class UnityQuitBridge : MonoBehaviour
{
    private const string PipeEnvironmentVariable = "UNITY_DESKTOP_LAYER_TEST_QUIT_PIPE";
    private static UnityQuitBridge _instance;

    private string _pipeName;
    private Thread _serverThread;
    private int _quitRequested;
    private volatile bool _stopServer;

    private void Awake()
    {
        if (_instance != null && _instance != this)
        {
            Destroy(gameObject);
            return;
        }

        _instance = this;
        DontDestroyOnLoad(gameObject);
        _pipeName = Environment.GetEnvironmentVariable(PipeEnvironmentVariable);
        if (string.IsNullOrWhiteSpace(_pipeName))
        {
            Debug.Log("UnityQuitBridge disabled: no host pipe was supplied.");
            return;
        }

        _serverThread = new Thread(PipeServerLoop) { IsBackground = true, Name = "UnityQuitBridgePipe" };
        _serverThread.Start();
        Debug.Log("UnityQuitBridge listening for a managed quit request.");
    }

    private void Update()
    {
        if (Interlocked.Exchange(ref _quitRequested, 0) == 0) return;

        Debug.Log("UnityQuitBridge received quit request; calling Application.Quit(0).");
        Application.Quit(0);
    }

    private void PipeServerLoop()
    {
        while (!_stopServer)
        {
            try
            {
                using (var pipe = new NamedPipeServerStream(_pipeName, PipeDirection.In, 1, PipeTransmissionMode.Byte, PipeOptions.None))
                {
                    pipe.WaitForConnection();
                    using (var reader = new System.IO.StreamReader(pipe))
                    {
                        if (string.Equals(reader.ReadLine(), "quit", StringComparison.OrdinalIgnoreCase))
                        {
                            Interlocked.Exchange(ref _quitRequested, 1);
                            return;
                        }
                    }
                }
            }
            catch (Exception) when (_stopServer)
            {
                return;
            }
            catch
            {
                Thread.Sleep(100);
            }
        }
    }

    private void OnDestroy()
    {
        if (_instance == this) _instance = null;
        _stopServer = true;
    }
}
