using System;
using System.Collections.Generic;
using System.IO;
using System.Linq;
using System.Text.Json;
using VisualCommander.Models;

namespace VisualCommander.Services
{
    /// <summary>
    /// Resultado de una carga del catálogo de comandos.
    /// </summary>
    public sealed class ResultadoCargaComandos
    {
        public List<Comando> Comandos { get; } = new();
        public List<AdvertenciaCarga> Advertencias { get; } = new();
        public List<ErrorCarga> Errores { get; } = new();
    }

    /// <summary>
    /// Aviso no bloqueante detectado durante la carga.
    /// </summary>
    public sealed class AdvertenciaCarga
    {
        public string Archivo { get; init; } = "";
        public string? ComandoId { get; init; }
        public string Mensaje { get; init; } = "";
    }

    /// <summary>
    /// Error bloqueante detectado durante la carga.
    /// El comando afectado se ignora; la carga continúa.
    /// </summary>
    public sealed class ErrorCarga
    {
        public string Archivo { get; init; } = "";
        public string? ComandoId { get; init; }
        public string Mensaje { get; init; } = "";
        public int? Linea { get; init; }
        public int? Posicion { get; init; }
    }

    /// <summary>
    /// Carga los comandos de fábrica (Data/comandos.json) y los personalizados
    /// (%APPDATA%\VisualCmdStudio\comandos_personalizados.json), los fusiona
    /// por Id (case-insensitive) dando prioridad a los personalizados, y
    /// devuelve el resultado junto con advertencias y errores.
    ///
    /// Doctrina: validación permisiva pero no mínima. Los errores bloquean
    /// solo el comando afectado (no la app); las advertencias no bloquean.
    /// </summary>
    public static class CatalogoComandosService
    {
        private const string OrigenFabrica = "fabrica";
        private const string OrigenPersonalizado = "personalizado";

        private static readonly JsonSerializerOptions OpcionesJson = new()
        {
            PropertyNameCaseInsensitive = true,
            ReadCommentHandling = JsonCommentHandling.Skip,
            AllowTrailingCommas = true
        };

        public static ResultadoCargaComandos Cargar()
        {
            var resultado = new ResultadoCargaComandos();

            // Fuente 1: fábrica (prioridad 0)
            var rutaFabrica = Path.Combine(AppContext.BaseDirectory, "Data", "comandos.json");
            if (!File.Exists(rutaFabrica))
                rutaFabrica = Path.Combine(AppContext.BaseDirectory, "comandos.json");

            var fabrica = CargarFuente(rutaFabrica, OrigenFabrica, resultado);

            // Fuente 2: personalizados (prioridad 10). Si no existe, no es error.
            var rutaPersonalizada = RutaComandosPersonalizados();
            var personalizados = File.Exists(rutaPersonalizada)
                ? CargarFuente(rutaPersonalizada, OrigenPersonalizado, resultado)
                : new List<Comando>();

            // Fusión por Id (case-insensitive): personalizado gana.
            var porId = new Dictionary<string, Comando>(StringComparer.OrdinalIgnoreCase);

            foreach (var c in fabrica)
                porId[c.Id] = c;

            foreach (var c in personalizados)
            {
                if (porId.TryGetValue(c.Id, out var existente))
                {
                    var origenExistente = existente.Origen;
                    if (origenExistente == OrigenFabrica)
                    {
                        c.SustituyeA = existente.Id;
                        resultado.Advertencias.Add(new AdvertenciaCarga
                        {
                            Archivo = rutaPersonalizada,
                            ComandoId = c.Id,
                            Mensaje = $"El comando '{c.Id}' personalizado sustituye al oficial. " +
                                      $"Revisa que su comportamiento sea el esperado."
                        });
                    }
                }
                porId[c.Id] = c;
            }

            resultado.Comandos.AddRange(porId.Values);
            return resultado;
        }

        private static string RutaComandosPersonalizados()
        {
            var appData = Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData);
            return Path.Combine(appData, "VisualCmdStudio", "comandos_personalizados.json");
        }

        private static List<Comando> CargarFuente(
            string ruta,
            string origen,
            ResultadoCargaComandos resultado)
        {
            var lista = new List<Comando>();

            if (!File.Exists(ruta))
            {
                resultado.Errores.Add(new ErrorCarga
                {
                    Archivo = ruta,
                    Mensaje = $"No se encontró el archivo de comandos ({origen})."
                });
                return lista;
            }

            List<Comando>? deserializados;
            try
            {
                var json = File.ReadAllText(ruta);
                deserializados = JsonSerializer.Deserialize<List<Comando>>(json, OpcionesJson);
            }
            catch (JsonException jex)
            {
                resultado.Errores.Add(new ErrorCarga
                {
                    Archivo = ruta,
                    Mensaje = $"Error de sintaxis JSON: {jex.Message}",
                    Linea = (int?)jex.LineNumber,
                    Posicion = (int?)jex.BytePositionInLine
                });
                return lista;
            }
            catch (Exception ex)
            {
                resultado.Errores.Add(new ErrorCarga
                {
                    Archivo = ruta,
                    Mensaje = $"Error inesperado al leer: {ex.GetType().Name}: {ex.Message}"
                });
                return lista;
            }

            if (deserializados == null)
            {
                resultado.Errores.Add(new ErrorCarga
                {
                    Archivo = ruta,
                    Mensaje = "El JSON raíz no es un array o está mal formado."
                });
                return lista;
            }

            foreach (var c in deserializados)
            {
                if (ValidarComando(c, ruta, origen, resultado))
                    lista.Add(c);
            }

            return lista;
        }

        private static bool ValidarComando(
            Comando c,
            string ruta,
            string origen,
            ResultadoCargaComandos resultado)
        {
            // --- Errores bloqueantes (el comando se ignora) ---

            if (string.IsNullOrWhiteSpace(c.Id))
            {
                resultado.Errores.Add(new ErrorCarga
                {
                    Archivo = ruta,
                    ComandoId = c.Nombre,
                    Mensaje = "Comando sin 'id'."
                });
                return false;
            }

            if (string.IsNullOrWhiteSpace(c.Nombre))
            {
                resultado.Errores.Add(new ErrorCarga
                {
                    Archivo = ruta,
                    ComandoId = c.Id,
                    Mensaje = "Comando sin 'nombre'."
                });
                return false;
            }

            if (c.Parametros != null)
            {
                foreach (var p in c.Parametros)
                {
                    if (string.IsNullOrWhiteSpace(p.Nombre))
                    {
                        resultado.Errores.Add(new ErrorCarga
                        {
                            Archivo = ruta,
                            ComandoId = c.Id,
                            Mensaje = "Parámetro sin 'nombre'."
                        });
                        return false;
                    }
                }
            }

            // --- Advertencias no bloqueantes ---

            if (c.Parametros != null)
            {
                foreach (var p in c.Parametros)
                {
                    if (p.ValoresPosibles != null && p.ValoresPosibles.Length > 0 &&
    (p.DescripcionValores == null || p.DescripcionValores.Count == 0))
                    {
                        resultado.Advertencias.Add(new AdvertenciaCarga
                        {
                            Archivo = ruta,
                            ComandoId = c.Id,
                            Mensaje = $"El parámetro '{p.Nombre}' tiene valores posibles sin descripción."
                        });
                    }

                    if (p.IncompatibleCon != null)
                    {
                        foreach (var inc in p.IncompatibleCon)
                        {
                            if (c.Parametros.All(q =>
                                    !string.Equals(q.Nombre, inc, StringComparison.OrdinalIgnoreCase)))
                            {
                                resultado.Advertencias.Add(new AdvertenciaCarga
                                {
                                    Archivo = ruta,
                                    ComandoId = c.Id,
                                    Mensaje = $"El parámetro '{p.Nombre}' declara incompatibilidad " +
                                              $"con '{inc}', que no existe en este comando."
                                });
                            }
                        }
                    }
                }
            }

            if (c.Ejemplos == null || c.Ejemplos.Count == 0)
            {
                resultado.Advertencias.Add(new AdvertenciaCarga
                {
                    Archivo = ruta,
                    ComandoId = c.Id,
                    Mensaje = "El comando no tiene ejemplos."
                });
            }

            // Origen: lo fija el servicio, no el JSON.
            c.Origen = origen;

            return true;
        }
    }
}