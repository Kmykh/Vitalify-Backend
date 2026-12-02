# Contrato de telemetría y comandos (firmware ESP32 ↔ backend)

Este documento define el mensaje que publica el wearable ESP32 con los signos vitales del paciente (firmware en `IOT/tesis_V01`, repositorio `Kmykh/IoT-Vitalfy`). Lo usan todos los adaptadores de entrada: el **receptor MQTT**, que es el camino real, y, solo en Development, el endpoint de pruebas y el simulador.

El backend lo interpreta en un solo lugar (`MensajeTelemetria`) y lo pasa al único puerto de entrada de la telemetría, `IRegistrarLectura`. El núcleo no sabe quién envió la lectura: solo guarda su `origen` (`Simulador`, `ApiDesarrollo` o `Mqtt`) para trazabilidad.

## Transporte: MQTT

En desarrollo, el broker es el del proyecto IoT (`IOT/tesis_V01/broker`, puerto 1883 en la laptop). En producción, es el Mosquitto de `docker-compose.prod.yml`: los wearables entran por el **8883 con TLS** y la API, por la red interna de Docker (ver [Firmware en producción](#firmware-en-producción) y [despliegue.md](despliegue.md)).

```
ESP32 (usuario = código)  ──QoS 1──>  Mosquitto (IOT/tesis_V01/broker)  ──QoS 1──>  ReceptorMqtt (backend)
   device/ESP32-001/telemetria                                                       → MensajeTelemetria → IRegistrarLectura
   device/ESP32-001/estado       (online / offline, retenido)                        → presencia + QR o "vinculado"
   device/ESP32-001/solicitudes  {"accion":"solicitar-qr"[,"motivo":"boton"]}       → QR nuevo

ESP32  <──QoS 1──  Mosquitto  <──QoS 1──  backend (misma conexión)
   device/ESP32-001/comandos     mostrar-qr, emparejando, vinculado, desvinculado, repetir-medicion
```

| Aspecto | Valor |
|---|---|
| Tópico de lecturas | `device/{codigo}/telemetria`. `{codigo}` es el código del dispositivo registrado en Vitalify (patrón `^[A-Z0-9-]{3,32}$`, por ejemplo `ESP32-001`). Es también el usuario MQTT del wearable |
| Tópico de estado | `device/{codigo}/estado`: `online` al conectar y `offline` como *last will* (lo publica el broker si el ESP32 desaparece). Ambos son retenidos |
| Tópico de comandos | `device/{codigo}/comandos`: lo publica el backend y lo lee el wearable (ver [Comandos al wearable](#comandos-al-wearable)) |
| Tópico de solicitudes | `device/{codigo}/solicitudes`: el wearable pide un QR nuevo con `{"accion":"solicitar-qr"}`; con BOOT (firmware 2.6), `{"accion":"solicitar-qr","motivo":"boton"}` |
| QoS | **1** (al menos una vez), en el wearable y en el backend |
| Formato | JSON en UTF-8 |
| Frecuencia | Una lectura por segundo (desde el 2026-11-21, para ver los signos en vivo en la app; antes, cada 10 s), y otra al instante si se confirma una caída. Sin red, el búfer del wearable guarda una cada 10 s y todas las caídas |
| Búfer del wearable | Hasta 360 lecturas (1 h) sin red ni broker; se envían en orden al volver |

**Backend (`src/Vitalify.Api/Entrada/Mqtt/ReceptorMqtt.cs`):**
- **Conexión:** entra como `vitalify-backend` con **sesión persistente** y un *client id* fijo. Así, lo que publiquen los wearables mientras el backend está caído queda en el broker (hasta 1000 mensajes) y llega al reconectar.
- **Suscripción:** `device/+/telemetria`, `device/+/estado` y `device/+/solicitudes`, con QoS 1.
- **Publicación:** los comandos salen por la **misma conexión** (no abre una segunda). Los casos de uso los encolan y el receptor los publica en orden; si el broker no está, esperan a la reconexión.
- **Configuración:** `Mqtt__Habilitado`, `Mqtt__Servidor`, `Mqtt__Puerto`, `Mqtt__Usuario` y `Mqtt__Clave`. En desarrollo, la clave es `MQTT_BACKEND_CLAVE` de `broker/.env`. Con un broker que exige TLS, `Mqtt__UsarTls=true`; el certificado se valida siempre (`Mqtt__ValidarCertificado=false` solo se acepta en Development, por ejemplo con un certificado autofirmado).
- **Código del dispositivo:** el del JSON debe coincidir con el del tópico; si no, el mensaje se ignora. El ACL del broker ya impide que un wearable publique en el tópico de otro.
- **Mensajes malformados:** se registran en el log y no detienen el receptor.

Con QoS 1, **el mismo mensaje puede llegar dos veces**: por ejemplo, si el PUBACK se pierde y el ESP32 reenvía desde su búfer. Por eso el backend deduplica por `(dispositivo, ts)`: una lectura repetida se ignora sin error y la ingesta es idempotente.

## Mensaje

```json
{
  "dispositivo": "ESP32-001",
  "ts": "2026-09-30T14:05:10Z",
  "seq": 18234,
  "fc": 82,
  "fr": 16,
  "spo2": 97,
  "temp": 36.8,
  "pas": 118,
  "pad": 76,
  "caida": false,
  "bateria": 87
}
```

| Campo | Tipo | Obligatorio | Unidad | Descripción |
|---|---|:---:|---|---|
| `dispositivo` | texto | **sí** | — | Código del dispositivo. Se normaliza a mayúsculas |
| `ts` | texto o entero | **sí** | — | Momento de la **medición** (no el del envío). Ver [Marca de tiempo](#marca-de-tiempo) |
| `seq` | entero ≥ 0 | **sí** | — | Contador creciente del dispositivo. Se guarda para trazabilidad (detectar reinicios o huecos) |
| `fc` | número | no | lpm | Frecuencia cardíaca |
| `fr` | número | no | rpm | Frecuencia respiratoria |
| `spo2` | número | no | % | Saturación de oxígeno |
| `temp` | número | no | °C | Temperatura. Se guarda con un decimal |
| `pas` | número | no | mmHg | Presión arterial sistólica |
| `pad` | número | no | mmHg | Presión arterial diastólica |
| `caida` | booleano | no | — | `true` si el acelerómetro detectó una caída. Si falta, es `false` |
| `bateria` | número | no | % | Batería del wearable (0 a 100) |

- **Todas las variables son opcionales**, porque cada sensor puede fallar por separado: si el sensor de temperatura no mide, se omite `temp`. Un campo con `null` es lo mismo que un campo ausente.
- **Lo que envía el wearable de Vitalify:** `fc` (del ECG si los electrodos dan un ritmo confiable; si no, del PPG), `spo2`, `temp`, `fr`, `caida` y, desde el firmware 2.2, `bateria`.
  - **La frecuencia respiratoria la mide el wearable** y llega en `fr`. La enfermera solo la cuenta a mano si el sensor no tiene una vigente.
  - Desde el firmware 2.4, `fr` es la combinación de la del MPU6050 (inclinación del tórax) con la del pulso (arritmia sinusal respiratoria, amplitud del latido y línea de base del PPG; `fr_cardiaca.h` del firmware). Si coinciden (±4 rpm) se promedian, con doble peso al MPU; si el MPU no tiene FR (el paciente se mueve), cubre la del pulso. Para el backend sigue siendo una sola `fr`, del sensor.
  - Sin dedo no van `fc` ni `spo2`, salvo que la FC venga del ECG; sin sonda no va `temp`; sin paciente conectado no se envía nada.
  - **`bateria`** (0–100 %) va solo si el wearable tiene el divisor de la batería en el pin VP (`bateria.h` del firmware); sin él se omite. No es un signo: sola no hace una lectura.
  - **No mide `pas` ni `pad`.** La presión, el nivel de conciencia y el oxígeno suplementario los registra la enfermera con el asistente de toma manual (ver `docs/motor-clinico.md`).
  - **Solo envía mientras está `vinculado` y con la toma iniciada** (`"toma":true`; ver [Comandos al wearable](#comandos-al-wearable)).
  - `seq` vuelve a 0 cuando el ESP32 se reinicia.

Ejemplos reales, generados por `construirJsonTelemetria` del firmware:

```json
{"dispositivo":"ESP32-001","ts":"2026-09-30T14:05:10.250Z","seq":18234,"fc":82,"spo2":97,"temp":36.8,"caida":false}
{"dispositivo":"ESP32-001","ts":"2026-09-30T14:05:10.250Z","seq":5,"temp":-0.5,"caida":true}
{"dispositivo":"ESP32-001","ts":"2026-09-30T14:05:10.250Z","seq":18234,"fc":82,"fr":16,"spo2":97,"temp":36.8,"caida":false,"bateria":87}
```

`ContratoFirmwareTests` (backend) prueba que esos mismos JSON se interpretan sin errores. `IotMqttTests` los publica en un Mosquitto real y verifica que se registren.
- **Redondeo:** FC, FR, SpO2, PAS, PAD y batería se redondean a entero; la temperatura, a un decimal.
- **Campos extra:** se ignoran. Un campo conocido con un tipo incorrecto (por ejemplo `"fc": "82"`) invalida el mensaje.

### Marca de tiempo

- **Formatos aceptados:**
  - texto ISO 8601 en UTC, por ejemplo `"2026-09-30T14:05:10Z"` o `"2026-09-30T14:05:10.250Z"`. También se acepta un desfase (`-05:00`), que se convierte a UTC; sin zona, se asume UTC;
  - entero con el **epoch en milisegundos**, por ejemplo `1790777110250`.
- **Precisión:** se trunca a milisegundos. Dos mediciones distintas del mismo dispositivo **no pueden compartir `ts`**, porque se tomarían como duplicadas.
- **Hora del ESP32:** debe sincronizarse por NTP.

## Qué hace el backend con cada lectura

Las reglas se aplican en este orden:

1. **Marca de tiempo.** Se rechaza la lectura si `ts` está más de **2 minutos en el futuro**, o si es más antigua que **`Telemetria__HorasMaximasRetraso`** (24 h por defecto). Dentro de ese margen se acepta, porque puede venir del búfer offline del ESP32. Incidencia: `MarcaDeTiempoInvalida`.
2. **Dispositivo.** Si el código no está registrado, se registra `DispositivoDesconocido`. Si está registrado pero no vinculado a una hospitalización activa, se registra `DispositivoSinVincular`. En ninguno de los dos casos se guarda la lectura.
   - La resolución dispositivo → hospitalización se guarda en caché durante **15 s** (`Telemetria__SegundosCacheDispositivo`).
   - Vincular, liberar o egresar invalidan esa caché en la misma instancia. Con varias instancias, un vínculo nuevo o liberado tarda como máximo 15 s en reflejarse en las demás.
3. **Anterior a la vinculación.** Si `ts` es anterior al momento en que se vinculó el sensor a la hospitalización actual (`asignado_en`), la lectura se rechaza con la incidencia `AnteriorAVinculacion`: no es de este paciente. Pasa, por ejemplo, si el wearable vacía el búfer offline del paciente anterior después de un re-vínculo. Se revisa antes que los duplicados.
4. **Toma sin iniciar.** Tras vincular por QR, la toma queda pendiente hasta que la enfermera confirma que el wearable está colocado (`POST /pacientes/{id}/dispositivo/toma`). Una lectura sin toma, o medida antes de `toma_iniciada_en`, se rechaza con `TomaNoIniciada` **sin guardar una incidencia**: el firmware anterior a 2.6 ignora `"toma":false` y envía una por segundo igual. La vinculación manual inicia la toma al vincular.
5. **Duplicados.** Si ya existe una lectura con el mismo `(dispositivo, ts)`, el resultado es `Duplicada`: no se guarda otra fila ni se registra ninguna incidencia.
6. **Plausibilidad fisiológica.** Una variable fuera de rango se descarta sola, con la incidencia `FueraDeRango`, y las demás variables válidas de la misma lectura se guardan. Los rangos no son clínicos: sirven para detectar errores del sensor.

   | Variable | Rango válido (por defecto) | Configuración |
   |---|---|---|
   | FC | 20 a 250 lpm | `Telemetria__Rangos__Fc__Minimo`, `...__Maximo` |
   | FR | 4 a 60 rpm | `Telemetria__Rangos__Fr__...` |
   | SpO2 | 50 a 100 % | `Telemetria__Rangos__Spo2__...` |
   | Temperatura | 30.0 a 43.0 °C | `Telemetria__Rangos__Temperatura__...` |
   | PAS | 50 a 260 mmHg | `Telemetria__Rangos__Pas__...` |
   | PAD | 20 a 160 mmHg, y además PAS > PAD | `Telemetria__Rangos__Pad__...` |

6. **Presión.** Es un par. Si falta PAS o PAD, o si PAS ≤ PAD:
   - se descartan las dos;
   - se registra la incidencia `PresionIncompleta` con `requiere_nueva_lectura = true`;
   - se pide una nueva lectura al sensor por el puerto `ISolicitudNuevaLectura` (ver [Comando de nueva lectura](#comando-de-nueva-lectura)).

   Si PAS o PAD está fuera de rango, también se descarta el par, con la incidencia `FueraDeRango`.
7. **Sin nada válido.** Si no queda ninguna variable válida y no hay `caida`, no se guarda la lectura, solo las incidencias.
8. **Guardado.** En una transacción se guardan:
   - la lectura, en `vitalify_historial.lectura_signos`;
   - las incidencias;
   - el estado actual del paciente (`estado_signos_actual`), donde cada variable **solo avanza si su medición es más reciente**. Así, una lectura atrasada del búfer queda en el historial, pero no pisa un valor más nuevo.

   Después se publica el evento `LecturaRegistrada`: con él se calculan NEWS2 y MEWS (fase 4) y se disparan las alertas de caída y se cierran las de falta de señal (fase 6, ver [alertas-y-turnos.md](alertas-y-turnos.md)).

### Resultado

| Estado | Significado |
|---|---|
| `Aceptada` | Se guardó con todas sus variables |
| `AceptadaParcial` | Se guardó, pero se descartaron algunas variables (vienen en `incidencias`) |
| `Duplicada` | Ya existía: se ignoró sin error |
| `Rechazada` | No se guardó (el motivo viene en `incidencias`) |

## Estado de las variables al consultarlas

`GET /api/v1/pacientes/{id}/signos/actual` devuelve, por cada variable, su último valor válido, `medidoEn` y un `estado` que se calcula al leer:

| Estado | Condición |
|---|---|
| `vigente` | Se midió hace `Telemetria__SegundosVigencia` (90 s) o menos |
| `pendiente-actualizacion` | La última medición es más antigua: se mantiene el valor, pero ya no está al día (HU11 E2) |
| `sin-datos` | Nunca llegó un valor válido de esa variable |

Cada variable trae además su `fuente`: `sensor` o `manual`. El wearable no mide la presión, y la FR o la temperatura pueden faltarle (sin quietud, sin la sonda). Sin un valor vigente del sensor, `fr`, `temperatura`, `pas` y `pad` salen de la **última toma manual** que los trae (`medidoEn` = la hora de la toma). Están `vigente` mientras la toma cuente para el NEWS2 (`FrecuenciaTomaManual.Cuenta`, la misma regla del motor) y `pendiente-actualizacion` después, hasta el tope de 12 h. Así la app y el web muestran la presión tomada a mano. La FC y la SpO2 son siempre del sensor.

La señal del sensor (`senal`, también en `GET /pacientes/monitoreados`) puede ser:

| Señal | Condición |
|---|---|
| `con-datos` | Llegó alguna lectura en los últimos 2 × la vigencia (180 s) |
| `sin-senal` | No llega ninguna lectura en ese tiempo |
| `sin-datos` | Nunca llegó una lectura |

## Comandos al wearable

El backend le habla al wearable por `device/{codigo}/comandos`, con QoS 1 y JSON en UTF-8. El adaptador es `PublicadorComandosMqtt` y el contrato está en un solo lugar (`ContratoComandos`, con pruebas que fijan el JSON exacto). Cambiar estos mensajes es cambiar el firmware.

| `accion` | Retenido | Cuerpo | Cuándo |
|---|:-:|---|---|
| `mostrar-qr` | sí | `{"accion":"mostrar-qr","qr":"VTF1:ESP32-001:K7P3QX9M","expira":"2026-11-02T15:10:00Z"}` | Al conectarse sin vincular, al pedirlo, al vencer el anterior y tras liberar el sensor |
| `emparejando` | no | `{"accion":"emparejando","expira":"2026-11-02T15:05:00Z"}` | Una enfermera escaneó el QR y está registrando al paciente. `expira` es hasta cuándo puede confirmar la app (el vencimiento de su token) |
| `vinculado` | sí | `{"accion":"vinculado","cama":"MED-B-01","iniciales":"R.M.","toma":false}` | Se confirmó la vinculación (o se reconectó estando vinculado). `toma`: si ya puede enviar. Por QR llega en `false` y, cuando la enfermera confirma que está colocado, otra vez con `true`. La vinculación manual la manda en `true` |
| `desvinculado` | sí | `{"accion":"desvinculado"}` | Egreso o liberación del sensor (le sigue un `mostrar-qr`) |
| `repetir-medicion` | no | `{"accion":"repetir-medicion","variable":"presion","motivo":"..."}` | Llegó una medición incompleta (por ejemplo, PAS sin PAD). La incidencia queda con `requiere_nueva_lectura` |

- **Retenidos:** el broker guarda el último `mostrar-qr`, `vinculado` o `desvinculado`. Al reconectarse, el wearable recibe enseguida su estado actual.
- **Datos del paciente:** solo las **iniciales** (primera letra del primer nombre y del primer apellido, sin tildes) y la cama. Nunca el nombre, el DNI ni el diagnóstico.
- **QR:** el formato y la seguridad están en [`vinculacion-qr.md`](vinculacion-qr.md).

### Lo que debe hacer el firmware

1. **Suscribirse** a `device/{codigo}/comandos` con QoS 1 **cada vez que se conecta**: antes de publicar `online` o justo después.
2. **Estados de la pantalla:**

   | Estado | Pasa a este estado con | OLED | Telemetría |
   |---|---|---|---|
   | `esperando-qr` (al arrancar) | `mostrar-qr` o `desvinculado` | El QR y "Escanee para vincular" | **No envía** |
   | `emparejando` | `emparejando` | "Emparejando…" y cuánto le queda a la app | No envía |
   | `vinculado` sin toma | `vinculado` con `"toma":false` | "Conectado", cama e iniciales y si ya detecta el dedo y los electrodos | **No envía ni guarda**: descarta el búfer |
   | `vinculado` | `vinculado` con `"toma":true` (o sin el campo: un backend anterior) | Cama e iniciales (por ejemplo, `MED-B-01 · R.M.`) | Envía una lectura por segundo y al instante si hay una caída |

   Un `mostrar-qr` o un `desvinculado` también hace volver a `esperando-qr` desde cualquier estado.
3. **Dibujar el QR** a partir del texto de `qr`. El firmware (`tesis/vinculacion.cpp` y `tesis/pantallas.cpp`) lo hace así:
   - con el generador de Nayuki (`qrcodegen.c`, MIT). La librería `QRCode` de ricmoo no sirve: su `qrcode.h` choca con el del core ESP32 3.x;
   - la versión más chica en la que entra el texto: la 2 (25x25) con `ESP32-001`, y hasta la 3 con códigos de 32 caracteres. Corrección M, o mayor si entra en la misma versión;
   - oscuro sobre un cuadro claro de 64x64, a 2 píxeles por módulo;
   - a 4 px del borde de arriba: en las OLED bicolor, la franja sin píxeles entre las filas 15 y 16 cortaba los patrones de posición y el QR no se leía.

   Se comprobó con un lector de QR (zxing) sobre la imagen que dibuja el firmware, con y sin esa franja. Si `expira` ya pasó, mostrar "Código vencido" y pedir otro.
4. **No enviar telemetría hasta `vinculado` con `"toma":true`.** Al pasar a `esperando-qr` o a `vinculado` sin toma, **descartar el búfer offline**: esas lecturas eran del paciente anterior o de antes de colocarlo. Tras reconectarse, esperar el primer comando retenido antes de vaciar el búfer.
5. **Pedir un QR** publicando `{"accion":"solicitar-qr"}` en `device/{codigo}/solicitudes` (QoS 1). Hacerlo si al conectarse no llega ningún comando en unos segundos, si el QR venció, si se pulsa el botón y **si pasó el `expira` de `emparejando` sin que llegue `vinculado`** (sin hora o sin `expira`, a los 6 min). La pantalla nunca debe quedarse en "Emparejando": si la app todavía puede confirmar, el backend responde `emparejando` otra vez; si no, un `mostrar-qr` nuevo. **Con el botón, agregar `"motivo":"boton"`** (firmware 2.6): una persona con el wearable en la mano abandona el emparejamiento y el backend publica un `mostrar-qr` nuevo aunque la app todavía pudiera confirmar.
6. **`repetir-medicion`:** avisar en la OLED. Hoy el wearable no mide presión, así que no debería llegar.

### Broker

El ACL permite al backend escribir en `device/+/comandos` y a cada wearable leer el suyo. Para las solicitudes hacen falta estas dos líneas. Las tienen el ACL de producción ([`deploy/mosquitto/acl`](../deploy/mosquitto/acl)) y el del broker de desarrollo (`IOT/tesis_V01/broker/acl`); después de actualizar el de desarrollo, hay que reiniciar el broker:

```
user vitalify-backend
topic read device/+/solicitudes

pattern write device/%u/solicitudes
```

## Firmware en producción

En producción el wearable no habla con la laptop: sale a Internet hacia el dominio del servidor, por el puerto **8883 con TLS**. El broker exige usuario y clave y no acepta conexiones anónimas.

| Aspecto | Desarrollo | Producción |
|---|---|---|
| Host | Nombre mDNS de la laptop (o su IP en esa red) | El dominio, por ejemplo `vitalify-tesis.eastus2.cloudapp.azure.com` (el mismo `DOMINIO` del `.env` del servidor) |
| Puerto | 1883 | **8883** |
| Cliente | esp-mqtt sobre TCP (`MQTT_TRANSPORT_OVER_TCP`) | esp-mqtt sobre **TLS** (`MQTT_TRANSPORT_OVER_SSL`) con las raíces **ISRG Root X1 y X2** |
| Usuario | Código del dispositivo (`ESP32-001`) | Igual |
| Clave | La de `MQTT_DISPOSITIVOS` en `broker/.env` | La que se cargó con `mosquitto_passwd` en el `password_file` del servidor ([despliegue.md](despliegue.md#un-wearable-nuevo)) |

El firmware (`tesis/red.cpp`) cambia de modo según `secretos.h`, que no se versiona:

```cpp
// secretos.h (plantilla: secretos.example.h)
#define MQTT_BROKER_TLS "vitalify-tesis.eastus2.cloudapp.azure.com"
#define MQTT_PUERTO_TLS 8883
#ifdef MQTT_BROKER_TLS
static const char MQTT_CLAVE[] = "...";  // la del passwd del servidor
#else
static const char MQTT_CLAVE[] = "...";  // la de broker/.env
#endif
```

Con `MQTT_BROKER_TLS` definido:

1. **Espera la hora del NTP antes de conectarse.** El campo `ts` de cada lectura sale de ese reloj. Además, el certificado tiene fechas: el mbedTLS del core 3.3.11 no las revisa (`MBEDTLS_HAVE_TIME_DATE` está apagado), pero otro build podría hacerlo.
2. **Confía solo en las raíces de Let's Encrypt** (`tesis/raices_tls.h`):
   - **ISRG Root X1** (RSA, vence en 2035) e **ISRG Root X2** (ECDSA P-384, vence en 2040), descargadas de <https://letsencrypt.org/certs/>.
   - El certificado del dominio lo obtiene Caddy y se renueva cada ~60 días, pero las raíces no cambian, así que el firmware no se toca en cada renovación.
   - La cadena que sirve hoy el servidor es `dominio ← YE2 ← ISRG Root YE ← ISRG Root X2 ← ISRG Root X1`. Valida con cualquiera de las dos raíces; X2 queda de respaldo por si Let's Encrypt deja de enviar el tramo firmado por X1.
   - Nunca se desactiva la verificación.
3. **Usa el dominio, no la IP.** Le pasa a esp-mqtt el `hostname`, que va en el SNI y contra el que se valida el certificado. Los brokers por red de `REDES_WIFI` dejan de usarse.
4. Lo demás no cambia: QoS 1, *last will* `offline` retenido en `device/{codigo}/estado`, la suscripción a `comandos`, el búfer offline y los mismos tópicos. El handshake corre en la tarea de esp-mqtt (8 KB de pila) con 10 s de *timeout*.

Si el certificado no valida, la OLED dice "TLS: certificado?" y el monitor serie muestra los *flags* de mbedTLS.

Para probarlo sin dominio: con `DOMINIO=vitalify.localhost`, Caddy firma con su CA local, así que en `raices_tls.h` iría esa raíz (`root.crt` de Caddy) en lugar de las de Let's Encrypt. Ver ["Probarlo en la laptop"](despliegue.md#probarlo-en-la-laptop-sin-dominio).

## Probarlo con el wearable real

1. **Broker:** `cd IOT/tesis_V01/broker && docker compose up -d`.
2. **Backend:** en su `.env`, `Mqtt__Habilitado=true`, `Mqtt__Usuario=vitalify-backend` y `Mqtt__Clave` igual a `MQTT_BACKEND_CLAVE` de `broker/.env`. Después, `dotnet run --project src/Vitalify.Api`. En `/health` aparece `mqtt: Healthy`.
3. **Wearable:** en la misma red Wi-Fi que la laptop y registrado como `ESP32-001`. Al conectarse muestra un QR. La enfermera lo escanea con `POST /api/v1/vinculaciones/escaneo` y confirma con `POST /api/v1/vinculaciones/confirmar`; también puede usar la vía manual, `POST /pacientes/{id}/dispositivo`. Con `mosquitto_sub -t 'device/+/comandos' -v` (con un usuario que pueda leer ese tópico) se ven los comandos.
4. **Verificar:** `GET /api/v1/pacientes/{id}/signos/actual`, `.../riesgo` y `/pacientes/monitoreados` (con `conexionSensor: "en-linea"`).

## Probarlo sin hardware (solo en Development)

**Opción 1: el endpoint de desarrollo** (necesita un token de administrador):

```bash
curl -X POST http://localhost:5080/api/v1/dev/telemetria \
  -H "Authorization: Bearer <accessToken de administrador>" -H "Content-Type: application/json" \
  -d '{"dispositivo":"ESP32-001","ts":"2026-09-30T14:05:10Z","seq":1,"fc":82,"fr":16,"spo2":97,"temp":36.8,"pas":118,"pad":76}'
```

Responde `{ "estado": "Aceptada", "codigoDispositivo": "...", "medidoEn": "...", "incidencias": [] }`, o un 400 con un error por cada campo inválido del contrato. La ruta no existe fuera de Development.

**Opción 2: el simulador.** Con `Simulador__Habilitado=true`, cada `Simulador__IntervaloSegundos` (10 por defecto, mínimo 5) envía una lectura por cada dispositivo vinculado, con el escenario de `Simulador__Escenarios__{codigo}`:

| Escenario | Qué genera |
|---|---|
| `Estable` (por defecto) | Valores normales con ruido pequeño |
| `Deterioro` | Empeora gradualmente durante `Simulador__MinutosDeterioro` (30) |
| `Caida` | Estable, con `caida=true` cada `Simulador__LecturasEntreCaidas` (18) lecturas |
| `SensorDefectuoso` | FC 400 cada 4 lecturas, presión sin diastólica cada 5 y sin temperatura en las lecturas 6 a 17 de cada 24 |
| `DeterioroRapido` | Como `Deterioro`, pero llega a NEWS2 ≥ 7 en 5 min: sirve para ver una alerta alta y su escalamiento sin hardware |

La semilla (`Simulador__Semilla`) hace que las secuencias sean reproducibles.
