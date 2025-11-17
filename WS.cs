using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using Fleck;
using Main.Core.Model.Default.pi;
using Main.Core.Store.Conf;
using Main.Core.Store.Pub.Pi;
using Main.Core.Store.Pub.Pi.client;
using Main.Core.Store.Pub.Pi.rebus;
using Main.Core.Store.Pub.Pi.server;
using Main.Core.Store.State;
using Newtonsoft.Json;
using TR.Core.Lite;
using TR.Core.Task.Base;

namespace Main.Core.Task.Default.Pi;

public class WS : trTask
{
	private class MsgModel
	{
		public string rid { get; set; }

		public string type { get; set; }

		public object data { get; set; }

		public string date { get; set; }

		public string time { get; set; }
	}

	private global::Main.Core.Store.Conf.Pi piConf = null;

	public static List<string> ping_clients = new List<string>();

	public Action<string> onMessage = null;

	private WebSocketServer server = null;

	private static object lockWord = new object();

	private static object callLockWord = new object();

	public static Dictionary<string, IWebSocketConnection> ip_scoket_Dic { get; set; } = new Dictionary<string, IWebSocketConnection>();

	public static Dictionary<string, IWebSocketConnection> group_members { get; set; } = new Dictionary<string, IWebSocketConnection>();

	public static string wsAddress { get; set; }

	protected override bool doCheck()
	{
		piConf = AppLite.C<global::Main.Core.Store.Conf.Pi>();
		Ws.wsInstance = this;
		return base.doCheck();
	}

	private string getLocalIp()
	{
		IPHostEntry host = Dns.GetHostEntry(Dns.GetHostName());
		string ip = "";
		IPAddress[] addressList = host.AddressList;
		foreach (IPAddress p in addressList)
		{
			if (p.AddressFamily == AddressFamily.InterNetwork)
			{
				ip = p.ToString();
			}
		}
		return ip;
	}

	protected override bool doMain()
	{
		Ws.wsInstance = this;
		FleckLog.Level = LogLevel.Debug;
		wsAddress = $"ws://{getLocalIp()}:{piConf.WS_PORT}";
		server = new WebSocketServer(wsAddress);
		server.Start(delegate(IWebSocketConnection socket)
		{
			IWebSocketConnectionInfo connectionInfo = socket.ConnectionInfo;
			string clientId = connectionInfo.ClientIpAddress + ":" + connectionInfo.ClientPort;
			socket.OnOpen = delegate
			{
				lock (lockWord)
				{
					if (!ip_scoket_Dic.ContainsKey(clientId))
					{
						ip_scoket_Dic.Add(clientId, socket);
					}
				}
				if (onMessage != null)
				{
					onMessage("[" + clientId + "] joined");
				}
				Console.WriteLine("[" + clientId + "] joined");
			};
			socket.OnClose = delegate
			{
				lock (lockWord)
				{
					if (ip_scoket_Dic.ContainsKey(clientId))
					{
						ip_scoket_Dic.Remove(clientId);
					}
					if (group_members.ContainsKey(clientId))
					{
						group_members.Remove(clientId);
					}
					IEnumerable<reg> source = Ws.device_list.Values.Where((reg n) => n.clientId == clientId);
					reg reg2 = source.FirstOrDefault();
					if (reg2 != null)
					{
						Ws.device_list.Remove(reg2.udid);
					}
				}
				if (onMessage != null)
				{
					onMessage("[" + clientId + "] left");
				}
				Console.WriteLine("[" + clientId + "] left");
			};
			socket.OnMessage = delegate(string message)
			{
				onMessage.MsgModel msgModel = AppLite.F.Parse<onMessage.MsgModel>(message);
				if (!string.IsNullOrEmpty(msgModel.rid) && Ws.callback_list.ContainsKey(msgModel.rid))
				{
					if (Ws.callback_list[msgModel.rid](clientId, msgModel))
					{
						Ws.callback_list.Remove(msgModel.rid);
					}
				}
				else if (msgModel.name == "group")
				{
					lock (lockWord)
					{
						if (!group_members.ContainsKey(clientId))
						{
							group_members.Add(clientId, socket);
						}
					}
				}
				else if (msgModel.name == "reg-prew")
				{
					reg_prew reg_prew2 = AppLite.F.Parse<reg_prew>(msgModel.data);
					global::Main.Core.Store.Conf.Pi pi = AppLite.C<global::Main.Core.Store.Conf.Pi>();
					pi.PREVIEW_CAMERA_URL = $"http://{reg_prew2.ip}:8080/javascript_simple.html";
					pi.commit("PREVIEW_CAMERA_URL");
					Ws.PREVIEW_CAMERA_URL = pi.PREVIEW_CAMERA_URL;
				}
				else if (msgModel.name == "reg")
				{
					if (onMessage != null)
					{
						onMessage("Device [" + clientId + "] joined");
					}
					Console.WriteLine("Device [" + clientId + "] joined");
					reg reg2 = AppLite.F.Parse<reg>(msgModel.data);
					reg2.dateline = AppLite.F.getTimeStamp();
					if (string.IsNullOrEmpty(reg2.group))
					{
						reg2.group = "0";
					}
					if (!string.IsNullOrEmpty(reg2.udid))
					{
						reg2.clientId = clientId;
						lock (lockWord)
						{
							if (Ws.device_list.ContainsKey(reg2.udid))
							{
								Ws.device_list[reg2.udid] = reg2;
							}
							else
							{
								Ws.device_list.Add(reg2.udid, reg2);
							}
						}
						pi_device pi_device2 = AppLite.M<pi_device>().Where("udid", reg2.udid).Find<pi_device>();
						if (pi_device2 == null)
						{
							pi_device2 = AppLite.M<pi_device>();
						}
						pi_device2.udid = reg2.udid;
						pi_device2.ip = reg2.clientId;
						pi_device2.gid = int.Parse((reg2.group == null) ? "0" : reg2.group);
						pi_device2.cameras = AppLite.F.ParseToJson(reg2.cameras);
						pi_device2.camera = reg2.cameras.Count;
						pi_device2.dateline = reg2.dateline;
						if (pi_device2.ID > 0)
						{
							pi_device2.M().D().Save();
						}
						else
						{
							pi_device2.M().D().Add();
						}
					}
					ping model = new ping
					{
						clientIds = new List<string> { clientId }
					};
					wsSend(model);
				}
				if (msgModel.name == "pong")
				{
					lock (lockWord)
					{
						if (!ping_clients.Contains(clientId))
						{
							ping_clients.Add(clientId);
						}
						string text = "";
						foreach (KeyValuePair<string, reg> current in Ws.device_list)
						{
							if (current.Value.clientId == clientId)
							{
								text = current.Key;
								break;
							}
						}
						if (!string.IsNullOrEmpty(text) && Ws.device_list.ContainsKey(text))
						{
							Ws.device_list[text].dateline = AppLite.F.getTimeStamp();
						}
					}
				}
				if (onMessage != null)
				{
					onMessage($"{clientId}:{message}");
				}
				Console.WriteLine($"{clientId}:{message}");
			};
		});
		server.RestartAfterListenError = true;
		AppLite.Dely(heartbeat, piConf.WS_HEARTBEAT_TIME);
		return base.doMain();
	}

	public void wsSendGroup(wsGroupMsg msg)
	{
		group_members.ToList().ForEach(delegate(KeyValuePair<string, IWebSocketConnection> s)
		{
			s.Value.Send(AppLite.F.ParseToJson(msg));
		});
	}

	public List<string> wsSend(serverBase model)
	{
		List<string> clientIds = model.clientIds;
		if (model.name == "ping")
		{
			ping_clients.Clear();
		}
		else if (clientIds.Count != 0)
		{
		}
		var obj = new
		{
			type = model.type,
			rid = model.rid,
			time = AppLite.F.getLongTimeStamp(),
			data = AppLite.F.ParseToJson(new
			{
				name = model.name,
				dely = model.dely.ToString("0.00"),
				param = AppLite.F.ParseToJson(model.param)
			})
		};
		if (!string.IsNullOrEmpty(model.rid) && model.reply != null)
		{
			lock (callLockWord)
			{
				if (model.clear)
				{
					Ws.callback_list.Clear();
				}
				Ws.callback_list.Add(model.rid, model.reply);
			}
		}
		List<string> successList = new List<string>();
		long nowTime = AppLite.F.getTimeStamp() - piConf.WS_HEARTBEAT_TIME * 2;
		ip_scoket_Dic.ToList().ForEach(delegate(KeyValuePair<string, IWebSocketConnection> s)
		{
			if (clientIds.Count == 0 || clientIds.Contains(s.Key))
			{
				IEnumerable<reg> source = Ws.device_list.Values.Where((reg n) => n.clientId == s.Key);
				reg reg2 = source.FirstOrDefault();
				if (reg2 != null && Ws.device_list[reg2.udid].dateline > nowTime)
				{
					string message = AppLite.F.ParseToJson(obj);
					s.Value.Send(message);
					successList.Add(s.Key);
				}
			}
		});
		if (model.success != null)
		{
			model.success(string.Join(",", successList));
		}
		if (onMessage != null)
		{
			onMessage(AppLite.F.ParseToJson(obj));
		}
		return successList;
	}

	public void StopWs()
	{
		server.ListenerSocket.Close();
		server.ListenerSocket.Dispose();
		server = null;
	}

	private void heartbeat()
	{
		if (server != null)
		{
			ping pingModel = new ping();
			wsSend(pingModel);
			AppLite.Dely(heartbeat, piConf.WS_HEARTBEAT_TIME);
		}
	}

	public string sendData(string type, string name, string param = "", params string[] filterClientIds)
	{
		var dataModel = new { name, param };
		string msgData = JsonConvert.SerializeObject(new MsgModel
		{
			rid = "1",
			type = type,
			data = AppLite.F.ParseToJson(dataModel),
			date = DateTime.Now.ToString("yyyy-MM-dd"),
			time = DateTime.Now.ToString("HH:mm:ss")
		});
		ip_scoket_Dic.ToList().ForEach(delegate(KeyValuePair<string, IWebSocketConnection> s)
		{
			if (!filterClientIds.Contains(s.Key))
			{
				s.Value.Send(msgData);
			}
		});
		Console.WriteLine(msgData);
		AppLite.Log.Info(msgData);
		return msgData;
	}
}
