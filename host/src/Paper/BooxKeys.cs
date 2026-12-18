using System;
using System.Threading;
using System.Threading.Tasks;
using System.IO;
#if WIN_BLE
using System.Linq;
using Windows.Foundation;
using Windows.Devices.Bluetooth;
using Windows.Devices.Bluetooth.GenericAttributeProfile;
using Windows.Devices.Enumeration;
using Windows.Storage.Streams;
#endif

namespace CodexToolsHost.Paper
{
    // No keyboard capture and no forwarding of PC input. The HUD has exactly
    // two allowed keys. Never use the multicast NotifyValueAsync overload.
    internal sealed class BooxKeys : IDisposable
    {
        internal const string Name="BOOX P6+";
        internal static byte[] Report(int button,bool arrows)
        {
            if(button!=0 && button!=1)throw new ArgumentOutOfRangeException("button");
            return new byte[]{0,0,(byte)(arrows?(button==0?0x4f:0x50):(button==0?0x4e:0x4b)),0,0,0,0,0};
        }
        private volatile bool stopped;
        private volatile string status="正在启动";
        internal string Status {get{return status;}}
        internal bool Connected {get{return !stopped && status=="已连接";}}
        private readonly Action<string> trace;
        internal BooxKeys(Action<string> log){trace=log;}
        private void Set(string text)
        {
            if(!stopped && text!=status){status=text;if(trace!=null)trace(text);}
        }

#if WIN_BLE
        private GattServiceProvider provider;
        private GattLocalCharacteristic input,boot;
        private readonly object gate=new object();
        private volatile bool bootMode;
        private int busy;
        private static Guid Uuid(int n){return new Guid(n,0,0x1000,0x80,0,0,0x80,0x5f,0x9b,0x34,0xfb);}
        private static IBuffer Bytes(params byte[] bytes)
        {
            using(var writer=new DataWriter()){writer.WriteBytes(bytes);return writer.DetachBuffer();}
        }
        // Keyboard report ID 1. GATT identifies the report via 0x2908,
        // the eight-byte input value itself has no report ID prefix.
        private static readonly byte[] Map={
            0x05,1,0x09,6,0xa1,1,0x85,1,0x05,7,
            0x19,0xe0,0x29,0xe7,0x15,0,0x25,1,0x75,1,0x95,8,0x81,2,
            0x95,1,0x75,8,0x81,1,
            0x95,5,0x75,1,0x05,8,0x19,1,0x29,5,0x91,2,
            0x95,1,0x75,3,0x91,1,
            0x95,6,0x75,8,0x15,0,0x25,0x65,0x05,7,0x19,0,0x29,0x65,0x81,0,0xc0
        };
        private async Task<GattLocalCharacteristic> Characteristic(int id,GattCharacteristicProperties properties,
            byte[] value=null,byte reportType=0)
        {
            var parameters=new GattLocalCharacteristicParameters{
                CharacteristicProperties=properties,
                ReadProtectionLevel=GattProtectionLevel.EncryptionRequired,
                WriteProtectionLevel=GattProtectionLevel.EncryptionRequired
            };
            if(value!=null)parameters.StaticValue=Bytes(value);
            var made=await provider.Service.CreateCharacteristicAsync(Uuid(id),parameters).AsOperation();
            if(made.Error!=BluetoothError.Success)throw new IOException("创建特征失败 "+id.ToString("X")+" "+made.Error);
            var c=made.Characteristic;
            if(reportType!=0){
                var d=await c.CreateDescriptorAsync(Uuid(0x2908),new GattLocalDescriptorParameters{
                    StaticValue=Bytes(1,reportType),ReadProtectionLevel=GattProtectionLevel.EncryptionRequired
                }).AsOperation();
                if(d.Error!=BluetoothError.Success)throw new IOException("报告描述符不可用 "+d.Error);
            }
            if(value==null && (properties&GattCharacteristicProperties.Read)!=0)c.ReadRequested+=Read;
            if((properties&(GattCharacteristicProperties.Write|GattCharacteristicProperties.WriteWithoutResponse))!=0)c.WriteRequested+=Write;
            return c;
        }
        private async void Read(GattLocalCharacteristic c,GattReadRequestedEventArgs args)
        {
            var deferral=args.GetDeferral();
            try{
                var req=await args.GetRequestAsync().AsOperation();
                if(req==null)return;
                byte[] value=c.Uuid==Uuid(0x2a4e)?new[]{(byte)(bootMode?0:1)}:
                    new byte[(c.CharacteristicProperties&GattCharacteristicProperties.Notify)!=0?8:1];
                if(req.Offset>value.Length)req.RespondWithProtocolError(7);
                else req.RespondWithValue(Bytes(value.Skip((int)req.Offset).ToArray()));
            }catch(Exception){Set("蓝牙读取中断");}
            finally{deferral.Complete();}
        }
        private async void Write(GattLocalCharacteristic c,GattWriteRequestedEventArgs args)
        {
            var deferral=args.GetDeferral();
            try{
                var req=await args.GetRequestAsync().AsOperation();
                if(req==null)return;
                if(c.Uuid==Uuid(0x2a4e) && req.Value.Length==1)
                    using(var reader=DataReader.FromBuffer(req.Value))bootMode=reader.ReadByte()==0;
                if(req.Option==GattWriteOption.WriteWithResponse)req.Respond();
            }catch(Exception){Set("蓝牙写入中断");}
            finally{deferral.Complete();}
        }
        private readonly SemaphoreSlim changed=new SemaphoreSlim(0,1);
        private void Wake()
        {
            try{changed.Release();}catch(SemaphoreFullException){}
        }
        private void SubscribersChanged(GattLocalCharacteristic channel, object args){Wake();}
        private sealed class Endpoint
        {
            internal ulong Address;
            internal bool Connected;
        }
        private async Task<Endpoint> Target()
        {
            var endpoint=new Endpoint();
            var paired=await DeviceInformation.FindAllAsync(BluetoothLEDevice.GetDeviceSelectorFromPairingState(true),
                new[]{"System.Devices.Aep.DeviceAddress","System.Devices.Aep.IsConnected"},DeviceInformationKind.AssociationEndpoint).AsOperation();
            foreach(var d in paired){
                if(!d.Pairing.IsPaired || !string.Equals(Name,d.Name,StringComparison.OrdinalIgnoreCase))continue;
                object raw;
                if(!d.Properties.TryGetValue("System.Devices.Aep.DeviceAddress",out raw))continue;
                ulong candidate;
                if(!ulong.TryParse(Convert.ToString(raw).Replace(":","").Replace("-",""),
                    System.Globalization.NumberStyles.HexNumber,System.Globalization.CultureInfo.InvariantCulture,out candidate))continue;
                if(endpoint.Address!=0 && endpoint.Address!=candidate)throw new IOException("有多台同名设备");
                endpoint.Address=candidate;
                if(d.Properties.TryGetValue("System.Devices.Aep.IsConnected",out raw) && true.Equals(raw))
                    endpoint.Connected=true;
            }
            return endpoint;
        }
        private async Task<GattSubscribedClient> Find(GattLocalCharacteristic channel)
        {
            if(channel==null || channel.SubscribedClients.Count==0)return null;
            ulong address=(await Target()).Address;
            if(address==0)return null;
            foreach(var sub in channel.SubscribedClients){
                var id=sub.Session.DeviceId.Id;
                using(var peer=await BluetoothLEDevice.FromIdAsync(id).AsOperation()){
                    if(peer!=null && peer.BluetoothAddress==address && peer.DeviceInformation.Pairing.IsPaired &&
                        sub.Session.SessionStatus==GattSessionStatus.Active)return sub;
                }
            }
            return null;
        }
        private GattLocalCharacteristic Channel
        {
            get{return bootMode || (boot!=null && input!=null && input.SubscribedClients.Count==0 && boot.SubscribedClients.Count>0)?boot:input;}
        }
        private async Task Init()
        {
            var a=await BluetoothAdapter.GetDefaultAsync().AsOperation();
            if(a==null || !a.IsPeripheralRoleSupported)throw new IOException("蓝牙不支持外设模式");
            // Keep advertising while the reader forgets/re-pairs the PC.
            // Paired target and active subscription are required for every actual send.
            var result=await GattServiceProvider.CreateAsync(Uuid(0x1812)).AsOperation();
            if(result.Error!=BluetoothError.Success)throw new IOException("无法注册键盘 "+result.Error);
            provider=result.ServiceProvider;
            var r=GattCharacteristicProperties.Read;
            var w=GattCharacteristicProperties.WriteWithoutResponse;
            var n=GattCharacteristicProperties.Notify;
            await Characteristic(0x2a4a,r,new byte[]{0x11,1,0,2});
            await Characteristic(0x2a4b,r,Map);
            await Characteristic(0x2a4c,w);
            await Characteristic(0x2a4e,r|w);
            input=await Characteristic(0x2a4d,r|n,null,1);
            await Characteristic(0x2a4d,r|w|GattCharacteristicProperties.Write,null,2);
            boot=await Characteristic(0x2a22,r|n);
            await Characteristic(0x2a32,r|w|GattCharacteristicProperties.Write);
            lock(gate){
                if(stopped)return;
                input.SubscribedClientsChanged+=SubscribersChanged;
                boot.SubscribedClientsChanged+=SubscribersChanged;
                provider.StartAdvertising(new GattServiceProviderAdvertisingParameters{IsConnectable=true,IsDiscoverable=true});
            }
        }
        private async Task Run()
        {
            try{
                await Init();
                while(!stopped){
                    try{
                        var channel=Channel;
                        var peer=await Find(channel);
                        if(peer!=null)Set("已连接");
                        else if(provider.AdvertisementStatus==GattServiceProviderAdvertisementStatus.Aborted)Set("蓝牙广播已停止");
                        else if(channel!=null && channel.SubscribedClients.Count!=0)Set("未匹配到 BOOX 订阅");
                        else if(provider.AdvertisementStatus==GattServiceProviderAdvertisementStatus.Started ||
                                provider.AdvertisementStatus==GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData)
                        {
                            var endpoint=await Target();
                            if(endpoint.Address==0)Set("等待配对 BOOX P6+");
                            else if(endpoint.Connected)Set("蓝牙已连接，等待启用键盘");
                            else if(provider.AdvertisementStatus==GattServiceProviderAdvertisementStatus.StartedWithoutAllAdvertisementData)
                                Set("蓝牙广播不完整，等待连接");
                            else Set("已配对，等待小白马连接");
                        }
                        else Set("蓝牙广播 "+provider.AdvertisementStatus);
                    }catch(Exception ex){Set("等待重连 "+ex.HResult.ToString("X8"));}
                    // Subscription changes wake the loop immediately. Only check
                    // for missed radio/association changes at a low idle rate.
                    await changed.WaitAsync(Connected?12000:6000);
                }
            }catch(IOException e){Set(e.Message);}
             catch(Exception e){Set("启动失败 "+e.HResult.ToString("X8"));}
        }
        internal void Start(){Task.Run((Func<Task>)Run);}
        internal string Page(int button,bool arrows,Func<bool> stillAllowed)
        {
            if(!Connected)return status;
            if(Interlocked.Exchange(ref busy,1)!=0)return "翻页中";
            Task.Run(async delegate{
                try{
                    var channel=Channel;
                    var peer=await Find(channel);
                    if(stopped || peer==null || !stillAllowed())return;
                    bool sent=false,released=false;
                    try{
                        var key=await channel.NotifyValueAsync(Bytes(Report(button,arrows)),peer).AsOperation();
                        sent=key.Status==GattCommunicationStatus.Success;
                        await Task.Delay(48);
                    }catch(Exception){sent=false;}
                    // Always release to the same subscriber, even on send failure.
                    var up=await channel.NotifyValueAsync(Bytes(new byte[8]),peer).AsOperation();
                    released=up.Status==GattCommunicationStatus.Success;
                    if(!sent || !released)Set("按键发送失败");
                    else if(trace!=null)trace(button==0?"下一页已发送并释放":"上一页已发送并释放");
                }catch(Exception ex){Set("翻页中断 "+ex.HResult.ToString("X8"));}
                finally{Interlocked.Exchange(ref busy,0);}
            });
            return button==0?"A":"B";
        }
        public void Dispose()
        {
            lock(gate){
                stopped=true;
                if(input!=null)try{input.SubscribedClientsChanged-=SubscribersChanged;}catch(Exception){}
                if(boot!=null)try{boot.SubscribedClientsChanged-=SubscribersChanged;}catch(Exception){}
                if(provider!=null)try{provider.StopAdvertising();}catch(Exception){}
                Wake();
            }
        }
#else
        internal void Start(){Set("此测试构建未启用蓝牙");}
        internal string Page(int button,bool arrows,Func<bool> stillAllowed){return status;}
        public void Dispose(){stopped=true;}
#endif
    }
#if WIN_BLE
static class WinRtAsync
{
    internal static Task<T> AsOperation<T>(this IAsyncOperation<T> request)
    {
        var promise=new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        request.Completed=(completed,status)=>{
            try{promise.TrySetResult(completed.GetResults());}
            catch(Exception ex){promise.TrySetException(ex);}
        };
        return promise.Task;
    }
}
#endif
}
