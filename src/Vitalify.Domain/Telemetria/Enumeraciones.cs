namespace Vitalify.Domain.Telemetria;

public enum VariableSigno
{
    Fc = 1,
    Fr = 2,
    Spo2 = 3,
    Temperatura = 4,
    Pas = 5,
    Pad = 6,
    Bateria = 7,
}

/// <summary>Adaptador de entrada que envió la lectura. Solo sirve para trazabilidad: el núcleo no se comporta distinto.</summary>
public enum OrigenLectura
{
    Simulador = 1,
    ApiDesarrollo = 2,
    Mqtt = 3,
}

public enum TipoIncidencia
{
    FueraDeRango = 1,
    PresionIncompleta = 2,
    DispositivoDesconocido = 3,
    DispositivoSinVincular = 4,
    MarcaDeTiempoInvalida = 5,

    /// <summary>Medida antes de la vinculación vigente: es del búfer de otro paciente (o de antes de vincular).</summary>
    AnteriorAVinculacion = 6,

    /// <summary>
    /// La enfermera todavía no inició la toma (o se midió antes de iniciarla): el wearable se estaba emparejando o
    /// colocando. No se guarda una incidencia por lectura: el firmware anterior a 2.6 envía igual una por segundo.
    /// </summary>
    TomaNoIniciada = 7,
}

/// <summary>Estado de una variable al leerla: se calcula con la hora actual, no se guarda.</summary>
public enum EstadoVariable
{
    SinDatos = 1,
    Vigente = 2,
    PendienteActualizacion = 3,
}

/// <summary>Estado de la señal del sensor al leerla.</summary>
public enum EstadoSenal
{
    SinDatos = 1,
    ConDatos = 2,
    SinSenal = 3,
}
