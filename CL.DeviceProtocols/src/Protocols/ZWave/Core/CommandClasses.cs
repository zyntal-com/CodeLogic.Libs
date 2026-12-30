namespace CL.DeviceProtocols.Protocols.ZWave.Core;

/// <summary>Command class IDs. IDs from 0xF1 on are extended: two bytes on the wire (0xF100 and up).</summary>
/// <remarks>Generated from zwave-js <c>core/src/definitions/CommandClasses.ts</c>.</remarks>
public enum CommandClasses : ushort
{
    /// <summary>No Operation (0x00).</summary>
    NoOperation = 0x00,
    /// <summary>Z-Wave Protocol (0x01).</summary>
    ZWaveProtocol = 0x01,
    /// <summary>Z-Wave Long Range (0x04).</summary>
    ZWaveLongRange = 0x04,
    /// <summary>Basic (0x20).</summary>
    Basic = 0x20,
    /// <summary>Controller Replication (0x21).</summary>
    ControllerReplication = 0x21,
    /// <summary>Application Status (0x22).</summary>
    ApplicationStatus = 0x22,
    /// <summary>Z/IP (0x23).</summary>
    ZIP = 0x23,
    /// <summary>Binary Switch (0x25).</summary>
    BinarySwitch = 0x25,
    /// <summary>Multilevel Switch (0x26).</summary>
    MultilevelSwitch = 0x26,
    /// <summary>All Switch (0x27).</summary>
    AllSwitch = 0x27,
    /// <summary>Binary Toggle Switch (0x28).</summary>
    BinaryToggleSwitch = 0x28,
    /// <summary>Multilevel Toggle Switch (0x29).</summary>
    MultilevelToggleSwitch = 0x29,
    /// <summary>Scene Activation (0x2B).</summary>
    SceneActivation = 0x2B,
    /// <summary>Scene Actuator Configuration (0x2C).</summary>
    SceneActuatorConfiguration = 0x2C,
    /// <summary>Scene Controller Configuration (0x2D).</summary>
    SceneControllerConfiguration = 0x2D,
    /// <summary>Binary Sensor (0x30).</summary>
    BinarySensor = 0x30,
    /// <summary>Multilevel Sensor (0x31).</summary>
    MultilevelSensor = 0x31,
    /// <summary>Meter (0x32).</summary>
    Meter = 0x32,
    /// <summary>Color Switch (0x33).</summary>
    ColorSwitch = 0x33,
    /// <summary>Network Management Inclusion (0x34).</summary>
    NetworkManagementInclusion = 0x34,
    /// <summary>Pulse Meter (0x35).</summary>
    PulseMeter = 0x35,
    /// <summary>Basic Tariff Information (0x36).</summary>
    BasicTariffInformation = 0x36,
    /// <summary>HRV Status (0x37).</summary>
    HRVStatus = 0x37,
    /// <summary>HRV Control (0x39).</summary>
    HRVControl = 0x39,
    /// <summary>Demand Control Plan Configuration (0x3A).</summary>
    DemandControlPlanConfiguration = 0x3A,
    /// <summary>Demand Control Plan Monitor (0x3B).</summary>
    DemandControlPlanMonitor = 0x3B,
    /// <summary>Meter Table Configuration (0x3C).</summary>
    MeterTableConfiguration = 0x3C,
    /// <summary>Meter Table Monitor (0x3D).</summary>
    MeterTableMonitor = 0x3D,
    /// <summary>Meter Table Push Configuration (0x3E).</summary>
    MeterTablePushConfiguration = 0x3E,
    /// <summary>Prepayment (0x3F).</summary>
    Prepayment = 0x3F,
    /// <summary>Thermostat Mode (0x40).</summary>
    ThermostatMode = 0x40,
    /// <summary>Prepayment Encapsulation (0x41).</summary>
    PrepaymentEncapsulation = 0x41,
    /// <summary>Thermostat Operating State (0x42).</summary>
    ThermostatOperatingState = 0x42,
    /// <summary>Thermostat Setpoint (0x43).</summary>
    ThermostatSetpoint = 0x43,
    /// <summary>Thermostat Fan Mode (0x44).</summary>
    ThermostatFanMode = 0x44,
    /// <summary>Thermostat Fan State (0x45).</summary>
    ThermostatFanState = 0x45,
    /// <summary>Climate Control Schedule (0x46).</summary>
    ClimateControlSchedule = 0x46,
    /// <summary>Thermostat Setback (0x47).</summary>
    ThermostatSetback = 0x47,
    /// <summary>Rate Table Configuration (0x48).</summary>
    RateTableConfiguration = 0x48,
    /// <summary>Rate Table Monitor (0x49).</summary>
    RateTableMonitor = 0x49,
    /// <summary>Tariff Table Configuration (0x4A).</summary>
    TariffTableConfiguration = 0x4A,
    /// <summary>Tariff Table Monitor (0x4B).</summary>
    TariffTableMonitor = 0x4B,
    /// <summary>Door Lock Logging (0x4C).</summary>
    DoorLockLogging = 0x4C,
    /// <summary>Network Management Basic Node (0x4D).</summary>
    NetworkManagementBasicNode = 0x4D,
    /// <summary>Schedule Entry Lock (0x4E).</summary>
    ScheduleEntryLock = 0x4E,
    /// <summary>Z/IP 6LoWPAN (0x4F).</summary>
    ZIP6LoWPAN = 0x4F,
    /// <summary>Basic Window Covering (0x50).</summary>
    BasicWindowCovering = 0x50,
    /// <summary>Move To Position Window Covering (0x51).</summary>
    MoveToPositionWindowCovering = 0x51,
    /// <summary>Network Management Proxy (0x52).</summary>
    NetworkManagementProxy = 0x52,
    /// <summary>Schedule (0x53).</summary>
    Schedule = 0x53,
    /// <summary>Network Management Primary (0x54).</summary>
    NetworkManagementPrimary = 0x54,
    /// <summary>Transport Service (0x55).</summary>
    TransportService = 0x55,
    /// <summary>CRC-16 Encapsulation (0x56).</summary>
    CRC16Encapsulation = 0x56,
    /// <summary>Application Capability (0x57).</summary>
    ApplicationCapability = 0x57,
    /// <summary>Z/IP ND (0x58).</summary>
    ZIPND = 0x58,
    /// <summary>Association Group Information (0x59).</summary>
    AssociationGroupInformation = 0x59,
    /// <summary>Device Reset Locally (0x5A).</summary>
    DeviceResetLocally = 0x5A,
    /// <summary>Central Scene (0x5B).</summary>
    CentralScene = 0x5B,
    /// <summary>IP Association (0x5C).</summary>
    IPAssociation = 0x5C,
    /// <summary>Anti-Theft (0x5D).</summary>
    AntiTheft = 0x5D,
    /// <summary>Z-Wave Plus Info (0x5E).</summary>
    ZWavePlusInfo = 0x5E,
    /// <summary>Z/IP Gateway (0x5F).</summary>
    ZIPGateway = 0x5F,
    /// <summary>Multi Channel (0x60).</summary>
    MultiChannel = 0x60,
    /// <summary>Z/IP Portal (0x61).</summary>
    ZIPPortal = 0x61,
    /// <summary>Door Lock (0x62).</summary>
    DoorLock = 0x62,
    /// <summary>User Code (0x63).</summary>
    UserCode = 0x63,
    /// <summary>Humidity Control Setpoint (0x64).</summary>
    HumidityControlSetpoint = 0x64,
    /// <summary>Barrier Operator (0x66).</summary>
    BarrierOperator = 0x66,
    /// <summary>Network Management Installation and Maintenance (0x67).</summary>
    NetworkManagementInstallationAndMaintenance = 0x67,
    /// <summary>Z/IP Naming and Location (0x68).</summary>
    ZIPNamingAndLocation = 0x68,
    /// <summary>Mailbox (0x69).</summary>
    Mailbox = 0x69,
    /// <summary>Window Covering (0x6A).</summary>
    WindowCovering = 0x6A,
    /// <summary>Irrigation (0x6B).</summary>
    Irrigation = 0x6B,
    /// <summary>Supervision (0x6C).</summary>
    Supervision = 0x6C,
    /// <summary>Humidity Control Mode (0x6D).</summary>
    HumidityControlMode = 0x6D,
    /// <summary>Humidity Control Operating State (0x6E).</summary>
    HumidityControlOperatingState = 0x6E,
    /// <summary>Entry Control (0x6F).</summary>
    EntryControl = 0x6F,
    /// <summary>Configuration (0x70).</summary>
    Configuration = 0x70,
    /// <summary>Notification (0x71).</summary>
    Notification = 0x71,
    /// <summary>Manufacturer Specific (0x72).</summary>
    ManufacturerSpecific = 0x72,
    /// <summary>Powerlevel (0x73).</summary>
    Powerlevel = 0x73,
    /// <summary>Inclusion Controller (0x74).</summary>
    InclusionController = 0x74,
    /// <summary>Protection (0x75).</summary>
    Protection = 0x75,
    /// <summary>Lock (0x76).</summary>
    Lock = 0x76,
    /// <summary>Node Naming and Location (0x77).</summary>
    NodeNamingAndLocation = 0x77,
    /// <summary>Node Provisioning (0x78).</summary>
    NodeProvisioning = 0x78,
    /// <summary>Sound Switch (0x79).</summary>
    SoundSwitch = 0x79,
    /// <summary>Firmware Update Meta Data (0x7A).</summary>
    FirmwareUpdateMetaData = 0x7A,
    /// <summary>Grouping Name (0x7B).</summary>
    GroupingName = 0x7B,
    /// <summary>Remote Association Activation (0x7C).</summary>
    RemoteAssociationActivation = 0x7C,
    /// <summary>Remote Association Configuration (0x7D).</summary>
    RemoteAssociationConfiguration = 0x7D,
    /// <summary>Anti-Theft Unlock (0x7E).</summary>
    AntiTheftUnlock = 0x7E,
    /// <summary>Battery (0x80).</summary>
    Battery = 0x80,
    /// <summary>Clock (0x81).</summary>
    Clock = 0x81,
    /// <summary>Hail (0x82).</summary>
    Hail = 0x82,
    /// <summary>User Credential (0x83).</summary>
    UserCredential = 0x83,
    /// <summary>Wake Up (0x84).</summary>
    WakeUp = 0x84,
    /// <summary>Association (0x85).</summary>
    Association = 0x85,
    /// <summary>Version (0x86).</summary>
    Version = 0x86,
    /// <summary>Indicator (0x87).</summary>
    Indicator = 0x87,
    /// <summary>Proprietary (0x88).</summary>
    Proprietary = 0x88,
    /// <summary>Language (0x89).</summary>
    Language = 0x89,
    /// <summary>Time (0x8A).</summary>
    Time = 0x8A,
    /// <summary>Time Parameters (0x8B).</summary>
    TimeParameters = 0x8B,
    /// <summary>Geographic Location (0x8C).</summary>
    GeographicLocation = 0x8C,
    /// <summary>Multi Channel Association (0x8E).</summary>
    MultiChannelAssociation = 0x8E,
    /// <summary>Multi Command (0x8F).</summary>
    MultiCommand = 0x8F,
    /// <summary>Energy Production (0x90).</summary>
    EnergyProduction = 0x90,
    /// <summary>Manufacturer Proprietary (0x91).</summary>
    ManufacturerProprietary = 0x91,
    /// <summary>Screen Meta Data (0x92).</summary>
    ScreenMetaData = 0x92,
    /// <summary>Screen Attributes (0x93).</summary>
    ScreenAttributes = 0x93,
    /// <summary>Simple AV Control (0x94).</summary>
    SimpleAVControl = 0x94,
    /// <summary>Security (0x98).</summary>
    Security = 0x98,
    /// <summary>IP Configuration (0x9A).</summary>
    IPConfiguration = 0x9A,
    /// <summary>Association Command Configuration (0x9B).</summary>
    AssociationCommandConfiguration = 0x9B,
    /// <summary>Alarm Sensor (0x9C).</summary>
    AlarmSensor = 0x9C,
    /// <summary>Alarm Silence (0x9D).</summary>
    AlarmSilence = 0x9D,
    /// <summary>Sensor Configuration (0x9E).</summary>
    SensorConfiguration = 0x9E,
    /// <summary>Security 2 (0x9F).</summary>
    Security2 = 0x9F,
    /// <summary>IR Repeater (0xA0).</summary>
    IRRepeater = 0xA0,
    /// <summary>Authentication (0xA1).</summary>
    Authentication = 0xA1,
    /// <summary>Authentication Media Write (0xA2).</summary>
    AuthenticationMediaWrite = 0xA2,
    /// <summary>Generic Schedule (0xA3).</summary>
    GenericSchedule = 0xA3,
    /// <summary>Support/Control Mark (0xEF).</summary>
    SupportControlMark = 0xEF,
    /// <summary>Security Mark (0xF100).</summary>
    SecurityMark = 0xF100,
}
