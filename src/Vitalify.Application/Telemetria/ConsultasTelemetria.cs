using FluentValidation;
using Vitalify.Application.Clinica;
using Vitalify.Application.Vinculacion;
using Vitalify.Application.Comun;
using Vitalify.Application.Pacientes;
using Vitalify.Application.Puertos;
using Vitalify.Domain.Clinica;
using Vitalify.Domain.Telemetria;

namespace Vitalify.Application.Telemetria;

/// <summary>Textos estables de los estados calculados (los usa el cliente).</summary>
public static class TextosEstado
{
    public static string De(EstadoVariable estado) => estado switch
    {
        EstadoVariable.Vigente => "vigente",
        EstadoVariable.PendienteActualizacion => "pendiente-actualizacion",
        _ => "sin-datos",
    };

    public static string De(EstadoSenal senal) => senal switch
    {
        EstadoSenal.ConDatos => "con-datos",
        EstadoSenal.SinSenal => "sin-senal",
        _ => "sin-datos",
    };
}

/// <summary>Último valor válido de una variable, cuándo se midió y si sigue vigente.</summary>
/// <param name="Fuente"><c>sensor</c> (el wearable) o <c>manual</c> (la última toma de la enfermera); null sin valor.</param>
public sealed record VariableSignoDto(decimal? Valor, DateTime? MedidoEn, string Estado, string? Fuente = null)
{
    public const string FuenteSensor = "sensor";
    public const string FuenteManual = "manual";
}

public sealed record SignosActualesDto(
    Guid PacienteId,
    Guid HospitalizacionId,
    string? CodigoDispositivo,
    VariableSignoDto Fc,
    VariableSignoDto Fr,
    VariableSignoDto Spo2,
    VariableSignoDto Temperatura,
    VariableSignoDto Pas,
    VariableSignoDto Pad,
    DateTime? UltimaCaidaEn,
    int? Bateria,
    DateTime? UltimaLecturaEn,
    string Senal,
    string ConexionSensor);

/// <summary>
/// HU11: estado actual de los signos del paciente. El estado de cada variable se calcula al leer con
/// <see cref="IReloj"/>: si pasó la vigencia, se mantiene el último valor válido marcado como pendiente.
/// </summary>
/// <remarks>
/// El wearable no mide la presión, y la FR o la temperatura pueden faltarle (sin quietud, sin sonda). Sin un valor
/// vigente del sensor, la FR, la temperatura, la PAS y la PAD salen de la última toma manual que las trae, con
/// <c>fuente</c> = <c>manual</c>: vigentes mientras la toma cuente para el NEWS2 (<see cref="FrecuenciaTomaManual.Cuenta"/>,
/// la misma regla del motor), y pendientes de actualizar después, hasta 12 h. Antes, la presión tomada a mano no se
/// veía en la app.
/// </remarks>
public sealed class ObtenerSignosActuales(
    IRepositorioPacientes pacientes,
    IRepositorioHospitalizaciones hospitalizaciones,
    IRepositorioEstadoSignos estados,
    IRepositorioObservaciones observaciones,
    IRepositorioEvaluaciones evaluaciones,
    IPresenciaDispositivos presencia,
    OpcionesTelemetria opciones,
    OpcionesClinicas opcionesClinicas,
    IReloj reloj)
{
    public async Task<Resultado<SignosActualesDto>> EjecutarAsync(Guid pacienteId, CancellationToken ct = default)
    {
        if (await pacientes.ObtenerPorIdAsync(pacienteId, ct) is null)
        {
            return ErroresPaciente.NoEncontrado;
        }

        var activa = await hospitalizaciones.ObtenerLecturaActivaAsync(pacienteId, ct);
        if (activa is null)
        {
            return ErroresPaciente.SinHospitalizacionActivaNoEncontrada;
        }

        var ahora = reloj.AhoraUtc;
        var e = await estados.ObtenerAsync(activa.HospitalizacionId, ct);
        var tomas = await observaciones.ListarDesdeAsync(activa.HospitalizacionId, ahora - FrecuenciaTomaManual.TopeVigencia, ct);
        var ultimaEvaluacion = tomas.Count == 0 ? null : await evaluaciones.ObtenerUltimaAsync(activa.HospitalizacionId, ct);
        var vigente = TextosEstado.De(EstadoVariable.Vigente);

        VariableSignoDto Variable(decimal? valor, DateTime? medidoEn) =>
            new(valor, medidoEn, TextosEstado.De(Vigencia.EstadoDe(medidoEn, ahora, opciones.Vigencia)),
                valor is null ? null : VariableSignoDto.FuenteSensor);

        // Sin un valor vigente del sensor, la última toma manual que lo trae (la lista viene de la más reciente a la más vieja)
        VariableSignoDto ConTomaManual(VariableSignoDto sensor, Func<ObservacionEnfermeria, decimal?> valorDe)
        {
            if (sensor.Estado == vigente || tomas.FirstOrDefault(t => valorDe(t) is not null) is not { } toma)
            {
                return sensor;
            }

            var cuenta = FrecuenciaTomaManual.Cuenta(toma, ahora, ultimaEvaluacion, opcionesClinicas.ToleranciaToma);
            if (!cuenta && sensor.MedidoEn is { } delSensor && delSensor >= toma.ObservadaEn)
            {
                return sensor;  // las dos están viejas: se muestra la más reciente
            }

            return new VariableSignoDto(
                valorDe(toma), toma.ObservadaEn, cuenta ? vigente : TextosEstado.De(EstadoVariable.PendienteActualizacion),
                VariableSignoDto.FuenteManual);
        }

        return new SignosActualesDto(
            pacienteId,
            activa.HospitalizacionId,
            activa.CodigoDispositivo,
            Variable(e?.FcValor, e?.FcMedidoEn),
            ConTomaManual(Variable(e?.FrValor, e?.FrMedidoEn), t => t.Fr),
            Variable(e?.Spo2Valor, e?.Spo2MedidoEn),
            ConTomaManual(Variable(e?.TempValor, e?.TempMedidoEn), t => t.Temperatura),
            ConTomaManual(Variable(e?.PasValor, e?.PasMedidoEn), t => t.Pas),
            ConTomaManual(Variable(e?.PadValor, e?.PadMedidoEn), t => t.Pad),
            e?.UltimaCaidaEn,
            e?.Bateria,
            e?.UltimaLecturaEn,
            TextosEstado.De(Vigencia.SenalDe(e?.UltimaLecturaEn, ahora, opciones.Vigencia)),
            RegistrarPresenciaDispositivo.Texto(activa.CodigoDispositivo is { } codigo ? presencia.Obtener(codigo) : null));
    }
}

public sealed record ListarIncidenciasConsulta(
    DateTime? Desde = null, DateTime? Hasta = null, string? Dispositivo = null, string? Tipo = null, int Pagina = 1, int Tamano = 20);

public sealed class ListarIncidenciasValidador : AbstractValidator<ListarIncidenciasConsulta>
{
    public const int TamanoMaximo = 100;

    public ListarIncidenciasValidador()
    {
        RuleFor(c => c.Pagina).GreaterThanOrEqualTo(1).WithMessage("La página debe ser 1 o mayor.");
        RuleFor(c => c.Tamano).InclusiveBetween(1, TamanoMaximo).WithMessage($"El tamaño de página debe estar entre 1 y {TamanoMaximo}.");
        RuleFor(c => c.Tipo)
            .Must(t => t is null || Enumeraciones.TryParseNombre<TipoIncidencia>(t, out _))
            .WithMessage($"El tipo debe ser uno de: {Enumeraciones.Nombres<TipoIncidencia>()}.");
        RuleFor(c => c.Hasta)
            .Must((c, hasta) => c.Desde is null || hasta is null || c.Desde <= hasta)
            .WithMessage("hasta debe ser posterior a desde.");
    }
}

/// <summary>Log de incidencias de telemetría para el administrador: solo datos técnicos, nunca datos del paciente.</summary>
public sealed class ListarIncidencias(IValidator<ListarIncidenciasConsulta> validador, IRepositorioIncidencias incidencias)
{
    public async Task<Resultado<Pagina<IncidenciaDto>>> EjecutarAsync(ListarIncidenciasConsulta consulta, CancellationToken ct = default)
    {
        if (await validador.ValidarAsync(consulta, ct) is { } errorValidacion)
        {
            return errorValidacion;
        }

        TipoIncidencia? tipo = Enumeraciones.TryParseNombre<TipoIncidencia>(consulta.Tipo, out var t) ? t : null;
        var filtro = new FiltroIncidencias(
            consulta.Desde?.ToUniversalTime(), consulta.Hasta?.ToUniversalTime(),
            string.IsNullOrWhiteSpace(consulta.Dispositivo) ? null : consulta.Dispositivo.Trim().ToUpperInvariant(), tipo);

        var pagina = await incidencias.ListarAsync(filtro, consulta.Pagina, consulta.Tamano, ct);
        return pagina.Mapear(IncidenciaDto.Desde);
    }
}

/// <summary>Códigos de los dispositivos vinculados a una hospitalización activa (lo usa el simulador).</summary>
public interface IListarDispositivosVinculados
{
    Task<IReadOnlyList<string>> EjecutarAsync(CancellationToken ct = default);
}

public sealed class ListarDispositivosVinculados(IRepositorioHospitalizaciones hospitalizaciones) : IListarDispositivosVinculados
{
    public Task<IReadOnlyList<string>> EjecutarAsync(CancellationToken ct = default) =>
        hospitalizaciones.ListarCodigosDispositivosVinculadosAsync(ct);
}
