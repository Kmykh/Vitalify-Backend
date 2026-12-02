using System.Text;
using Vitalify.Application.Clinica;
using Vitalify.Application.Comun;
using Vitalify.Application.Pacientes;
using Vitalify.Application.Telemetria;
using Vitalify.Domain.Auditoria;
using Vitalify.Application.Tests.Fakes;
using Vitalify.Application.Vinculacion;
using Vitalify.Domain.Clinica;
using Vitalify.Domain.Dispositivos;
using Vitalify.Domain.Telemetria;

namespace Vitalify.Application.Tests.Vinculacion;

/// <summary>JSON exacto de los comandos al wearable: es el contrato con el firmware.</summary>
public class ContratoComandosTests
{
    public static TheoryData<ComandoDispositivo, string, bool> Comandos => new()
    {
        { new MostrarQr("VTF1:ESP32-001:K7P3QX9M", new DateTime(2026, 11, 2, 15, 10, 0, DateTimeKind.Utc)), """{"accion":"mostrar-qr","qr":"VTF1:ESP32-001:K7P3QX9M","expira":"2026-11-02T15:10:00Z"}""", true },
        { new Emparejando(new DateTime(2026, 11, 2, 15, 5, 0, DateTimeKind.Utc)), """{"accion":"emparejando","expira":"2026-11-02T15:05:00Z"}""", false },
        { new Vinculado("MED-B-01", "R.M.", Toma: false), """{"accion":"vinculado","cama":"MED-B-01","iniciales":"R.M.","toma":false}""", true },
        { new Vinculado("MED-B-01", "R.M.", Toma: true), """{"accion":"vinculado","cama":"MED-B-01","iniciales":"R.M.","toma":true}""", true },
        { new Desvinculado(), """{"accion":"desvinculado"}""", true },
        { new RepetirMedicion("presion", "Falta la diastólica"), """{"accion":"repetir-medicion","variable":"presion","motivo":"Falta la diastólica"}""", false },
    };

    [Theory]
    [MemberData(nameof(Comandos))]
    public void Cada_comando_tiene_su_json_y_si_va_retenido(ComandoDispositivo comando, string json, bool retenido)
    {
        Assert.Equal(json, ContratoComandos.SerializarTexto(comando));
        Assert.Equal(retenido, comando.Retenido);
        Assert.Equal("device/ESP32-001/comandos", ContratoComandos.Topico("ESP32-001"));
    }

    [Theory]
    [InlineData("""{"accion":"solicitar-qr"}""", true)]
    [InlineData("""{"accion":"SOLICITAR-QR","extra":1}""", true)]
    [InlineData("""{"accion":"reiniciar"}""", false)]
    [InlineData("solicitar-qr", false)]
    [InlineData("[]", false)]
    public void Solo_se_atiende_la_solicitud_de_qr_del_contrato(string payload, bool esSolicitud) =>
        Assert.Equal(esSolicitud, ContratoComandos.EsSolicitudQr(Encoding.UTF8.GetBytes(payload)));

    [Theory]
    [InlineData("""{"accion":"solicitar-qr","motivo":"boton"}""", true)]
    [InlineData("""{"accion":"solicitar-qr","motivo":"BOTON"}""", true)]
    [InlineData("""{"accion":"solicitar-qr"}""", false)]
    [InlineData("""{"accion":"solicitar-qr","motivo":"vencido"}""", false)]
    [InlineData("""{"accion":"solicitar-qr","motivo":1}""", false)]
    public void El_motivo_boton_distingue_a_una_persona_del_wearable_solo(string payload, bool porBoton) =>
        Assert.Equal(porBoton, ContratoComandos.LeerSolicitudQr(Encoding.UTF8.GetBytes(payload))!.PorBoton);
}

public class VinculacionPorQrTests
{
    private readonly Escenario _e = new();

    private string UltimoQr(string dispositivo) => _e.Comandos.De<MostrarQr>(dispositivo).Last().Qr;

    private async Task<Dispositivo> SensorEnLineaAsync(string codigo = "ESP32-001")
    {
        var sensor = _e.AgregarDispositivo(codigo);
        Assert.True(await _e.RegistrarPresencia().EjecutarAsync(codigo, "online"));
        return sensor;
    }

    private static TomaManualComando TomaInicial() => new()
    {
        Oxigeno = new OxigenoTomado(false),
        Conciencia = new ConcienciaTomada(DespiertoCoherente: true, ConfusionNueva: false),
        Presion = new PresionTomada([new LecturaPresionTomada(120, 80)]),
    };

    private ConfirmarVinculacionComando Confirmacion(string token, Guid camaId, string documento = "45879632") =>
        new(token, new PacienteVinculacion(null, "Rosa Mendoza Quispe", "Dni", documento, "1958-04-12", null, false),
            camaId, "Neumonía adquirida en la comunidad", TomaInicial(), _e.EnfermeraId, "10.0.0.7");

    [Fact]
    public async Task Al_conectarse_un_sensor_disponible_recibe_un_qr_y_uno_en_mantenimiento_nada()
    {
        await SensorEnLineaAsync();
        var mantenimiento = _e.AgregarDispositivo("ESP32-002");
        mantenimiento.EnviarAMantenimiento();

        await _e.RegistrarPresencia().EjecutarAsync("ESP32-002", "online");
        await _e.RegistrarPresencia().EjecutarAsync("DESCONOCIDO", "online");

        var (dispositivo, comando, retenido) = Assert.Single(_e.Comandos.Publicados);
        Assert.Equal(("ESP32-001", "mostrar-qr", true), (dispositivo, comando.Accion, retenido));
    }

    [Fact]
    public async Task Si_se_reconecta_durante_un_escaneo_recibe_emparejando_y_no_invalida_el_token()
    {
        await SensorEnLineaAsync();
        var escaneo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));

        await _e.RegistrarPresencia().EjecutarAsync("ESP32-001", "online");

        Assert.Equal(["mostrar-qr", "emparejando", "emparejando"], _e.Comandos.Publicados.Select(p => p.Comando.Accion));
        var confirmada = await _e.ConfirmarVinculacion().EjecutarAsync(Confirmacion(escaneo.Valor.TokenVinculacion, _e.AgregarCama().Id));
        Assert.True(confirmada.EsExito, confirmada.EsExito ? null : confirmada.Error.Codigo);
    }

    [Fact]
    public async Task La_solicitud_de_qr_genera_uno_nuevo_y_si_esta_vinculado_reenvia_vinculado()
    {
        await SensorEnLineaAsync();
        var solicitud = Encoding.UTF8.GetBytes("""{"accion":"solicitar-qr"}""");

        Assert.Equal(SincronizarPantallaDispositivo.QrPublicado, await _e.AtenderSolicitud().EjecutarAsync("ESP32-001", solicitud));
        Assert.Equal(2, _e.Comandos.De<MostrarQr>("ESP32-001").Count());
        Assert.Null(await _e.AtenderSolicitud().EjecutarAsync("ESP32-001", Encoding.UTF8.GetBytes("""{"accion":"otra"}""")));

        var escaneo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));
        await _e.ConfirmarVinculacion().EjecutarAsync(Confirmacion(escaneo.Valor.TokenVinculacion, _e.AgregarCama().Id));

        Assert.Equal(SincronizarPantallaDispositivo.Vinculado, await _e.AtenderSolicitud().EjecutarAsync("ESP32-001", solicitud));
        Assert.Equal(new Vinculado("MED-B-01", "R.M.", Toma: false), _e.Comandos.Publicados.Last().Comando);
    }

    [Fact]
    public async Task El_boton_del_wearable_cancela_un_emparejamiento_colgado_y_publica_un_qr_nuevo()
    {
        await SensorEnLineaAsync();
        var escaneo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));
        var solicitud = Encoding.UTF8.GetBytes("""{"accion":"solicitar-qr"}""");
        var boton = Encoding.UTF8.GetBytes("""{"accion":"solicitar-qr","motivo":"boton"}""");

        // El wearable solo (al reconectarse o al vencer algo) no rompe la vinculación que la enfermera está haciendo.
        Assert.Equal(SincronizarPantallaDispositivo.Emparejando, await _e.AtenderSolicitud().EjecutarAsync("ESP32-001", solicitud));

        // Quien tiene el wearable en la mano pulsa BOOT: QR nuevo y el token anterior ya no confirma.
        Assert.Equal(SincronizarPantallaDispositivo.QrPublicado, await _e.AtenderSolicitud().EjecutarAsync("ESP32-001", boton));
        Assert.Equal("mostrar-qr", _e.Comandos.Publicados.Last().Comando.Accion);
        var confirmada = await _e.ConfirmarVinculacion().EjecutarAsync(Confirmacion(escaneo.Valor.TokenVinculacion, _e.AgregarCama().Id));
        Assert.Equal(ErroresVinculacion.VinculacionNoValida.Codigo, confirmada.Error.Codigo);
    }

    [Fact]
    public async Task Si_la_enfermera_sale_sin_confirmar_el_wearable_vuelve_a_mostrar_un_qr_al_instante()
    {
        var sensor = await SensorEnLineaAsync();
        var escaneo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));
        Assert.Equal("emparejando", _e.Comandos.Publicados.Last().Comando.Accion);

        var cancelado = await _e.CancelarEmparejamiento().EjecutarAsync(
            new CancelarEmparejamientoComando(escaneo.Valor.TokenVinculacion, _e.EnfermeraId, "10.0.0.7"));

        Assert.True(cancelado.EsExito);
        Assert.Equal(("mostrar-qr", true), (_e.Comandos.Publicados.Last().Comando.Accion, _e.Comandos.Publicados.Last().Retenido));
        Assert.Contains(_e.Auditoria.Registros, r => r.Accion == AccionAuditoria.EmparejamientoCancelado);
        Assert.Equal(EstadoDispositivo.Disponible, sensor.Estado);

        // El QR nuevo se puede escanear de inmediato.
        var otraVez = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));
        Assert.True(otraVez.EsExito);
    }

    [Fact]
    public async Task Cancelar_con_un_token_que_ya_no_es_el_vigente_no_toca_el_escaneo_de_otra_enfermera()
    {
        await SensorEnLineaAsync();
        var qr = UltimoQr("ESP32-001");
        var primero = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(qr, _e.EnfermeraId, null));
        var segundo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(qr, _e.EnfermeraId, null));
        var publicados = _e.Comandos.Publicados.Count;

        var cancelado = await _e.CancelarEmparejamiento().EjecutarAsync(
            new CancelarEmparejamientoComando(primero.Valor.TokenVinculacion, _e.EnfermeraId, null));

        Assert.True(cancelado.EsExito);
        Assert.Equal(publicados, _e.Comandos.Publicados.Count);
        var confirmada = await _e.ConfirmarVinculacion().EjecutarAsync(Confirmacion(segundo.Valor.TokenVinculacion, _e.AgregarCama().Id));
        Assert.True(confirmada.EsExito);
    }

    [Fact]
    public async Task Cancelar_sin_token_es_un_error_de_validacion()
    {
        var resultado = await _e.CancelarEmparejamiento().EjecutarAsync(new CancelarEmparejamientoComando(" ", _e.EnfermeraId, null));

        Assert.Equal(TipoError.Validacion, resultado.Error.Tipo);
        Assert.Contains("tokenVinculacion", resultado.Error.Detalles.Keys);
    }

    [Fact]
    public async Task Tras_vincular_por_qr_el_wearable_no_toma_datos_hasta_que_la_enfermera_inicia_la_toma()
    {
        await SensorEnLineaAsync();
        var escaneo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));
        var confirmada = await _e.ConfirmarVinculacion().EjecutarAsync(Confirmacion(escaneo.Valor.TokenVinculacion, _e.AgregarCama().Id));
        var pacienteId = confirmada.Valor.Respuesta.Paciente.Id;

        Assert.Null(confirmada.Valor.Respuesta.Dispositivo.TomaIniciadaEn);
        Assert.Equal(new Vinculado("MED-B-01", "R.M.", Toma: false), _e.Comandos.Publicados.Last().Comando);

        // Lo que mide mientras se coloca se descarta, sin dejar una incidencia por lectura.
        var antes = await _e.RegistrarLectura().EjecutarAsync(Lectura("ESP32-001", _e.Reloj.AhoraUtc));
        Assert.Equal(nameof(EstadoIngesta.Rechazada), antes.Valor.Estado);
        Assert.Equal(nameof(TipoIncidencia.TomaNoIniciada), Assert.Single(antes.Valor.Incidencias).Tipo);
        Assert.Empty(_e.Historial.Lecturas);
        Assert.Empty(_e.Historial.Incidencias);
        Assert.True(Assert.Single((await _e.ListarPacientesMonitoreados().EjecutarAsync()).Valor.Items).TomaSensorPendiente);

        _e.Reloj.Avanzar(TimeSpan.FromSeconds(40));
        var iniciada = await _e.IniciarTomaSensor().EjecutarAsync(new IniciarTomaSensorComando(pacienteId, _e.EnfermeraId, "10.0.0.7"));

        Assert.True(iniciada.EsExito);
        Assert.Equal(_e.Reloj.AhoraUtc, iniciada.Valor.TomaIniciadaEn);
        Assert.Equal("en-linea", iniciada.Valor.ConexionSensor);
        Assert.Equal(new Vinculado("MED-B-01", "R.M.", Toma: true), _e.Comandos.Publicados.Last().Comando);
        Assert.Contains("ESP32-001", _e.Resolutor.Invalidaciones);
        Assert.Contains(_e.Auditoria.Registros, r => r.Accion == AccionAuditoria.TomaSensorIniciada);

        // Una lectura del búfer medida antes del inicio tampoco entra; las de después, sí.
        var delBufer = await _e.RegistrarLectura().EjecutarAsync(Lectura("ESP32-001", _e.Reloj.AhoraUtc.AddSeconds(-5)));
        Assert.Equal(nameof(EstadoIngesta.Rechazada), delBufer.Valor.Estado);
        var despues = await _e.RegistrarLectura().EjecutarAsync(Lectura("ESP32-001", _e.Reloj.AhoraUtc.AddSeconds(1)));
        Assert.Equal(nameof(EstadoIngesta.Aceptada), despues.Valor.Estado);
        Assert.False(Assert.Single((await _e.ListarPacientesMonitoreados().EjecutarAsync()).Valor.Items).TomaSensorPendiente);

        // Repetirlo no cambia la hora de inicio ni vuelve a auditar.
        _e.Reloj.Avanzar(TimeSpan.FromMinutes(1));
        var otraVez = await _e.IniciarTomaSensor().EjecutarAsync(new IniciarTomaSensorComando(pacienteId, _e.EnfermeraId, null));
        Assert.Equal(iniciada.Valor.TomaIniciadaEn, otraVez.Valor.TomaIniciadaEn);
        Assert.Single(_e.Auditoria.Registros, r => r.Accion == AccionAuditoria.TomaSensorIniciada);
    }

    [Fact]
    public async Task La_vinculacion_manual_inicia_la_toma_en_el_mismo_momento()
    {
        var sensor = _e.AgregarDispositivo("ESP32-009");
        var ingreso = await _e.RegistrarIngresoPaciente().EjecutarAsync(new RegistrarIngresoPacienteComando(
            "Rosa Mendoza Quispe", "Dni", "45879632", "1958-04-12", null, _e.AgregarCama().Id, "Neumonía", _e.EnfermeraId, null));

        var vinculado = await _e.VincularDispositivo().EjecutarAsync(new VincularDispositivoComando(ingreso.Valor.Id, sensor.Id, _e.EnfermeraId, null));

        Assert.True(vinculado.EsExito);
        Assert.Equal(new Vinculado("MED-B-01", "R.M.", Toma: true), _e.Comandos.Publicados.Last().Comando);
        var aceptada = await _e.RegistrarLectura().EjecutarAsync(Lectura("ESP32-009", _e.Reloj.AhoraUtc));
        Assert.Equal(nameof(EstadoIngesta.Aceptada), aceptada.Valor.Estado);
    }

    [Fact]
    public async Task Iniciar_la_toma_de_un_paciente_sin_sensor_responde_404()
    {
        var ingreso = await _e.RegistrarIngresoPaciente().EjecutarAsync(new RegistrarIngresoPacienteComando(
            "Rosa Mendoza Quispe", "Dni", "45879632", "1958-04-12", null, _e.AgregarCama().Id, "Neumonía", _e.EnfermeraId, null));

        var resultado = await _e.IniciarTomaSensor().EjecutarAsync(new IniciarTomaSensorComando(ingreso.Valor.Id, _e.EnfermeraId, null));

        Assert.Equal(ErroresPaciente.SinDispositivo.Codigo, resultado.Error.Codigo);
    }

    private static LecturaTelemetria Lectura(string codigo, DateTime medidoEn) =>
        new(codigo, medidoEn, 1, new SignosMedidos(Fc: 82, Spo2: 97, Temperatura: 36.8m), Caida: false, OrigenLectura.ApiDesarrollo);

    [Fact]
    public async Task Si_el_historial_falla_la_vinculacion_queda_hecha_y_se_avisa_que_registren_la_toma_de_nuevo()
    {
        var sensor = await SensorEnLineaAsync();
        var escaneo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));
        _e.Historial.ErroresAlGuardar.Enqueue(ErroresComunes.Concurrencia);

        var resultado = await _e.ConfirmarVinculacion().EjecutarAsync(Confirmacion(escaneo.Valor.TokenVinculacion, _e.AgregarCama().Id));

        Assert.True(resultado.EsExito);
        Assert.Equal([AvisosClinicos.ObservacionInicialNoGuardada], resultado.Valor.Respuesta.Avisos);
        Assert.Null(resultado.Valor.Respuesta.Riesgo);
        Assert.NotNull(resultado.Valor.FalloObservacionInicial);
        Assert.Equal(EstadoDispositivo.Asignado, sensor.Estado);
        Assert.Empty(_e.Historial.Observaciones);
        Assert.Equal("vinculado", _e.Comandos.Publicados.Last().Comando.Accion);
        Assert.Contains("ESP32-001", _e.Resolutor.Invalidaciones);
    }

    [Fact]
    public async Task Una_cama_ocupada_no_deja_nada_a_medias()
    {
        var sensor = await SensorEnLineaAsync();
        var ocupada = await _e.IngresarAsync("MED-B-09", "11111111");
        var escaneo = await _e.EscanearQr().EjecutarAsync(new EscanearQrComando(UltimoQr("ESP32-001"), _e.EnfermeraId, null));
        var guardados = _e.UnidadDeTrabajo.Guardados;

        var resultado = await _e.ConfirmarVinculacion().EjecutarAsync(
            Confirmacion(escaneo.Valor.TokenVinculacion, _e.Camas.Camas.Single(c => c.Codigo == "MED-B-09").Id));

        Assert.Equal("cama-ocupada", resultado.Error.Codigo);
        Assert.Equal(guardados, _e.UnidadDeTrabajo.Guardados);
        Assert.Equal(EstadoDispositivo.Disponible, sensor.Estado);
        Assert.NotNull(ocupada);
    }

    [Fact]
    public async Task El_worker_renueva_solo_los_qr_vencidos_de_sensores_en_linea_y_disponibles()
    {
        await SensorEnLineaAsync("ESP32-001");
        await SensorEnLineaAsync("ESP32-002");
        _e.AgregarDispositivo("ESP32-003"); // nunca se conectó
        await _e.RegistrarPresencia().EjecutarAsync("ESP32-002", "offline");

        Assert.Equal(0, await _e.RenovarCodigos().EjecutarAsync());

        _e.Reloj.Avanzar(TimeSpan.FromMinutes(10));
        Assert.Equal(1, await _e.RenovarCodigos().EjecutarAsync());
        Assert.Equal(2, _e.Comandos.De<MostrarQr>("ESP32-001").Count());
        Assert.Single(_e.Comandos.De<MostrarQr>("ESP32-002"));
    }

    [Fact]
    public async Task Con_escala_2_las_lecturas_siguientes_del_wearable_se_puntuan_con_esa_escala()
    {
        var ficha = await _e.IngresarAsync();
        await _e.VincularAsync(ficha.Id, _e.AgregarDispositivo());

        var cambio = await _e.CambiarEscalaSpo2().EjecutarAsync(new CambiarEscalaSpo2Comando(ficha.Id, "escala2", "EPOC con hipercapnia", Guid.NewGuid(), null));
        // FC 95 suma 1: el puntaje cambia respecto de la evaluación del cambio de escala, así que esta sí se guarda.
        await _e.RegistrarLectura().EjecutarAsync(_e.Lectura(new SignosMedidos(Fc: 95, Spo2: 89, Temperatura: 36.8m), segundos: 1));

        Assert.True(cambio.EsExito);
        Assert.Contains("ESP32-001", _e.Resolutor.Invalidaciones);
        var ultima = _e.Historial.Evaluaciones.Last();
        Assert.Equal((OrigenEvaluacion.Lectura, EscalaSpo2.Escala2), (ultima.Origen, ultima.EscalaSpo2));
        Assert.Equal(0, ultima.News2().Puntos[ParametroClinico.Spo2]); // 89 % en escala 2 sin oxígeno = 0 (en escala 1 serían 3)
    }
}
