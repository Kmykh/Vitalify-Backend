using Vitalify.Application.Comun;
using Vitalify.Application.Puertos;
using Vitalify.Application.Telemetria;
using Vitalify.Application.Vinculacion;
using Vitalify.Domain.Auditoria;

namespace Vitalify.Application.Pacientes;

public sealed record IniciarTomaSensorComando(Guid PacienteId, Guid UsuarioId, string? Ip);

/// <param name="TomaIniciadaEn">Desde este momento se aceptan las lecturas del sensor.</param>
/// <param name="ConexionSensor"><c>en-linea</c>, <c>fuera-de-linea</c> o <c>desconocida</c>: si no está en línea, empezará a enviar al reconectarse.</param>
public sealed record TomaSensorDto(
    Guid PacienteId, Guid HospitalizacionId, Guid DispositivoId, string CodigoDispositivo, DateTime TomaIniciadaEn, string ConexionSensor);

/// <summary>
/// La enfermera confirma que el wearable ya está colocado y empieza la toma de datos. Tras vincular por QR, el sensor
/// queda "vinculado" pero sin enviar: así no se guarda ni se puntúa lo que mide mientras se empareja y se coloca. Desde
/// <see cref="TomaSensorDto.TomaIniciadaEn"/> la ingesta acepta sus lecturas y el wearable recibe <c>vinculado</c> con
/// <c>"toma":true</c>. Repetirlo no cambia la hora de inicio.
/// </summary>
public sealed class IniciarTomaSensor(
    IRepositorioPacientes pacientes,
    IRepositorioDispositivos dispositivos,
    IRepositorioHospitalizaciones hospitalizaciones,
    IRepositorioAuditoria auditoria,
    IUnidadDeTrabajo unidadDeTrabajo,
    IResolutorDispositivos resolutorDispositivos,
    IPresenciaDispositivos presencia,
    ServicioCodigosVinculacion servicioCodigos,
    IReloj reloj)
{
    public async Task<Resultado<TomaSensorDto>> EjecutarAsync(IniciarTomaSensorComando comando, CancellationToken ct = default)
    {
        if (await pacientes.ObtenerPorIdAsync(comando.PacienteId, ct) is null)
        {
            return ErroresPaciente.NoEncontrado;
        }

        var hospitalizacion = await hospitalizaciones.ObtenerActivaDePacienteAsync(comando.PacienteId, ct);
        if (hospitalizacion is null)
        {
            return ErroresPaciente.SinHospitalizacionActivaNoEncontrada;
        }

        var asignacion = await hospitalizaciones.ObtenerAsignacionVigenteAsync(hospitalizacion.Id, ct);
        if (asignacion is null)
        {
            return ErroresPaciente.SinDispositivo;
        }

        var dispositivo = (await dispositivos.ObtenerPorIdAsync(asignacion.DispositivoId, ct))!;
        var ahora = reloj.AhoraUtc;
        if (asignacion.IniciarToma(ahora, comando.UsuarioId))
        {
            auditoria.Agregar(RegistroAuditoria.Registrar(
                AccionAuditoria.TomaSensorIniciada, ahora, comando.UsuarioId, comando.Ip,
                $"Dispositivo {dispositivo.Id} de la hospitalización {hospitalizacion.Id}."));

            var guardado = await unidadDeTrabajo.GuardarCambiosAsync(ct);
            if (!guardado.EsExito)
            {
                return guardado.Error;
            }

            // La caché recordaba la asignación sin toma: sin esto, las lecturas se seguirían descartando 15 s.
            resolutorDispositivos.Invalidar(dispositivo.Codigo);
        }

        // También si ya estaba iniciada: el wearable pudo perder el comando retenido anterior.
        await servicioCodigos.PublicarVinculadoAsync(dispositivo, ct);

        return new TomaSensorDto(
            hospitalizacion.PacienteId, hospitalizacion.Id, dispositivo.Id, dispositivo.Codigo, asignacion.TomaIniciadaEn!.Value,
            RegistrarPresenciaDispositivo.Texto(presencia.Obtener(dispositivo.Codigo)));
    }
}
