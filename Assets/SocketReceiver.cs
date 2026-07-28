using System;
using System.Collections.Concurrent;
using System.Text;
using UnityEngine;
using NativeWebSocket;

public class SocketReceiver : MonoBehaviour
{
    private WebSocket websocket;
    private readonly ConcurrentQueue<string> messageQueue = new ConcurrentQueue<string>();

    public async void Connect(string serverUrl)
    {
        try
        {
            Debug.Log($"[SocketReceiver] Connect 시작: {serverUrl}");
            websocket = new WebSocket(serverUrl);

            websocket.OnOpen += () => Debug.Log("[SocketReceiver] Connected");
            websocket.OnError += (e) => Debug.LogError($"[SocketReceiver] Error: {e}");
            websocket.OnClose += (e) => Debug.Log($"[SocketReceiver] Closed: {e}");
            websocket.OnMessage += (bytes) =>
            {
                messageQueue.Enqueue(Encoding.UTF8.GetString(bytes));
            };

            await websocket.Connect();
            Debug.Log("[SocketReceiver] Connect await 완료");
        }
        catch (Exception ex)
        {
            Debug.LogError($"[SocketReceiver] 연결 중 예외: {ex}");
        }
    }

    void Update()
    {
#if !UNITY_WEBGL || UNITY_EDITOR
        websocket?.DispatchMessageQueue();
#endif
    }

    public bool TryDequeueMessage(out string message)
    {
        return messageQueue.TryDequeue(out message);
    }

    public bool SendStartSignal()
    {
        if (websocket != null && websocket.State == WebSocketState.Open)
        {
            _ = websocket.SendText("START");
            return true;
        }
        return false;
    }

    public async void SendBytes(byte[] data)
    {
        if (websocket != null && websocket.State == WebSocketState.Open)
        {
            await websocket.Send(data);
        }
    }

    private async void OnApplicationQuit()
    {
        if (websocket != null) await websocket.Close();
    }
}