using Vitalify.Domain.Comun;
using Vitalify.Domain.Dispositivos;

namespace Vitalify.Domain.Hospitalizaciones;

/// <summary>
/// Qué sensor estuvo con qué hospitalización y cuándo. Mientras <see cref="LiberadoEn"/> es nulo, la asignación
/// está vigente. Vincular y liberar cambian también el estado del <see cref="Dispositivo"/>, para que ambos no
/// queden en desacuerdo.
/// </summary>
/// <remarks>
/// La toma del sensor empieza en <see cref="TomaIniciadaEn"/>. Al vincular por QR queda pendiente hasta que la
/// enfermera confirma que el wearable ya está bien colocado: lo que mide mientras se empareja y se coloca no es del
/// paciente. La vinculación manual la inicia en el mismo momento.
/// </remarks>
public sealed class AsignacionDispositivo
{
    public Guid Id { get; private set; }
    public Guid DispositivoId { get; private set; }
    public Guid HospitalizacionId { get; private set; }
    public DateTime AsignadoEn { get; private set; }
    public Guid AsignadoPor { get; private set; }
    public DateTime? LiberadoEn { get; private set; }
    public Guid? LiberadoPor { get; private set; }
    public MotivoLiberacion? MotivoLiberacion { get; private set; }
    public DateTime? TomaIniciadaEn { get; private set; }
    public Guid? TomaIniciadaPor { get; private set; }

    private AsignacionDispositivo()
    {
    }

    public bool EstaVigente => LiberadoEn is null;

    /// <summary>La enfermera ya inició la toma: desde <see cref="TomaIniciadaEn"/> se aceptan las lecturas del sensor.</summary>
    public bool TomaIniciada => TomaIniciadaEn is not null;

    /// <param name="iniciarToma">true: la toma empieza ya (vinculación manual); false: espera a <see cref="IniciarToma"/> (por QR).</param>
    public static AsignacionDispositivo Vincular(
        Dispositivo dispositivo, Hospitalizacion hospitalizacion, DateTime ahora, Guid usuarioId, bool iniciarToma = true)
    {
        ArgumentNullException.ThrowIfNull(dispositivo);
        ArgumentNullException.ThrowIfNull(hospitalizacion);

        if (!hospitalizacion.EstaActiva)
        {
            throw new ExcepcionDeDominio("Solo se puede vincular un sensor a una hospitalización activa.");
        }

        dispositivo.Asignar();
        return new AsignacionDispositivo
        {
            Id = Guid.NewGuid(),
            DispositivoId = dispositivo.Id,
            HospitalizacionId = hospitalizacion.Id,
            AsignadoEn = ahora,
            AsignadoPor = usuarioId,
            TomaIniciadaEn = iniciarToma ? ahora : null,
            TomaIniciadaPor = iniciarToma ? usuarioId : null,
        };
    }

    /// <summary>La enfermera confirma que el wearable ya está colocado: empieza la toma.</summary>
    /// <returns>false si ya estaba iniciada (repetirlo no cambia nada).</returns>
    public bool IniciarToma(DateTime ahora, Guid usuarioId)
    {
        if (!EstaVigente)
        {
            throw new ExcepcionDeDominio("La asignación ya fue liberada.");
        }

        if (TomaIniciada)
        {
            return false;
        }

        TomaIniciadaEn = ahora < AsignadoEn ? AsignadoEn : ahora;
        TomaIniciadaPor = usuarioId;
        return true;
    }

    public void Liberar(Dispositivo dispositivo, MotivoLiberacion motivo, DateTime ahora, Guid usuarioId)
    {
        ArgumentNullException.ThrowIfNull(dispositivo);

        if (dispositivo.Id != DispositivoId)
        {
            throw new ExcepcionDeDominio("El dispositivo no corresponde a esta asignación.");
        }

        if (!EstaVigente)
        {
            throw new ExcepcionDeDominio("La asignación ya fue liberada.");
        }

        dispositivo.Liberar();
        LiberadoEn = ahora;
        LiberadoPor = usuarioId;
        MotivoLiberacion = motivo;
    }
}
