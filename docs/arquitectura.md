# Arquitectura de Thrud

Borrador 1, 16 de diciembre de 2026. Todo es propuesta salvo lo marcado como **medido**. Las decisiones que faltan por tomar están al final.

## Visión general

```text
fuente .thrud
   │  léxico, sintaxis, nombres, tipos
   ▼
IR tipada ──────────► generador de C# ──► se compila con el juego
   │  optimización
   ▼
bytecode tipado ────► VM (todas las plataformas)
   │
   └────────────────► IL (solo donde hay JIT)
```

| Proyecto | Contenido | NativeAOT / IL2CPP |
|---|---|---|
| `Thrud.Runtime` | Memoria no administrada, formato de bytecode, verificador y VM | Sí |
| `Thrud.Compiler` | Análisis, tipos, IR y emisores de bytecode y C# | Sí |
| `Thrud.Jit` | Traducción de bytecode a IL | No |
| `Thrud.Tests` | Tests, incluida la comparación entre backends | – |
| `Thrud.AotSmoke` | Comprueba que el núcleo se publica y funciona con NativeAOT | Sí |
| `Thrud.Benchmarks` | Medidas de rendimiento | – |

`Thrud.Runtime` no depende de nadie. Un juego puede distribuir solo el runtime si no necesita compilar scripts en el equipo del jugador. Las integraciones serán proyectos aparte, `Thrud.Godot` y `Thrud.Unity`, sobre la misma interfaz de anfitrión.

## Plataformas

Todo apunta solo a `net10.0`.

- **Godot 4.8** exige .NET 10.
- **Unity 7** compila con .NET 10 y C# 14 en las plataformas que lo admiten, según las [notas de la beta 7000.0.0b1](https://unity.com/releases/editor/beta/7000.0.0b1). Las demás siguen en .NET Standard 2.1 y C# 9, y ahí Thrud no funcionará hasta que Unity las migre. Es una beta: hay que revisarlo con la versión final.

El backend de IL se activa solo si `RuntimeFeature.IsDynamicCodeCompiled` es verdadero. Donde no lo sea, los mods van por la VM. Por eso la VM tiene que ser rápida por sí misma.

## Requisitos de los motores

Thrud se diseña para Godot 4.8 y Unity 7.0 en adelante. Ninguna decisión del núcleo se da por buena si no sirve en los dos.

| Aspecto | Godot | Unity | Consecuencia en Thrud |
|---|---|---|---|
| Ejecución | .NET con JIT en escritorio | CoreCLR o IL2CPP según plataforma | La VM es la base común; la IL es un acelerador opcional |
| Vectores | `float`, o `double` si el motor se compila en doble precisión | `float` | `Vector2/3/4` en `f32`; la doble precisión de Godot queda fuera al principio |
| Matrices y transformaciones | Base 3×3 más origen | Matriz 4×4 | Las define cada integración, no el núcleo |
| Ejes | Y arriba, mano derecha | Y arriba, mano izquierda | El lenguaje no define qué es «adelante»; lo aporta cada motor |
| Objetos | `GodotObject` | `UnityEngine.Object` | Identificadores opacos que resuelve la integración |
| Hilos | API del motor sobre todo en el hilo principal | Igual | Una instancia de Thrud pertenece a un solo hilo |
| Recarga en el editor | Descarga y recarga los ensamblados | Igual | Toda la memoria no administrada tiene dueño y se libera al descargar, sin estado estático |

Los scripts pueden ser portables o específicos. Los módulos comunes (`math`, colecciones, strings) son iguales en los dos motores. Los módulos `godot` y `unity` exponen la API de cada uno. No se intentará una API única que oculte las diferencias entre motores.

El generador de bindings se compilará para `netstandard2.0`, que es lo que piden los generadores de Roslyn. El código que genere sí usará .NET 10.

## Datos en memoria

- Todos los valores de Thrud son tipos no administrados con disposición conocida al compilar. No hay un tipo «valor dinámico» con etiqueta ni boxing.
- Cada función tiene un marco de registros de 8 bytes en una pila no administrada. Los structs mayores, como `Vector3`, ocupan registros contiguos.
- Los tipos matemáticos tendrán la misma disposición que los del motor, para pasarlos por puntero y sin copiarlos campo a campo. Cada integración lo comprobará al arrancar con `sizeof` y los desplazamientos de los campos.
- Los objetos del motor (nodos, GameObjects) no son punteros en el script. Son identificadores de 8 bytes, con índice y generación, que el anfitrión resuelve. Un objeto destruido se detecta en lugar de leer memoria liberada.
- La memoria temporal del frame sale de `NativeArena`, que se vacía de golpe.

## Gestión de memoria

**Decidido el 16 de diciembre de 2026:** structs por valor y conteo de referencias. Los detalles siguientes son propuesta.

**Structs.** Se copian por valor y viven en registros, dentro de otros structs o en arrays contiguos. Si no contienen referencias, copiarlos es copiar bytes, y solo esos se pueden pasar por lotes al motor. Si contienen alguna, copiarlos incrementa sus contadores.

**Clases, arrays y strings.** Viven en el espacio no administrado de su instancia. Cada objeto lleva una cabecera de 16 bytes:

| Campo | Tamaño | Uso |
|---|---:|---|
| Referencias fuertes | 4 bytes | A cero, el objeto se destruye |
| Referencias débiles | 4 bytes | A cero, y ya destruido, se libera su memoria |
| Tipo | 4 bytes | Indica qué campos son referencias |
| Longitud o marcas | 4 bytes | Número de elementos en arrays y strings |

Los contadores no son atómicos, porque cada instancia pertenece a un solo hilo. El límite de memoria de la instancia debe impedir que un contador desborde.

**Menos trabajo de conteo.** Los parámetros se prestan: quien llama mantiene vivo el objeto y la función llamada no toca el contador. Los resultados se entregan ya contados. El compilador elimina las parejas de incremento y decremento que se anulan.

**Ciclos.** Se rompen con referencias débiles (`weak`), que pasan a nulo en cuanto el objeto se destruye. Un ciclo sin romper ocupa memoria hasta que se cierra la instancia. En desarrollo, al cerrarla se listarán los objetos que seguían vivos.

**Liberación.** Usa una lista de pendientes y no llamadas recursivas, para que una lista enlazada muy larga de un mod no agote la pila. El trabajo se puede repartir entre frames. Si falta memoria, se termina antes de dar error. No habrá destructores escritos por el usuario, así que ese reparto no cambia el resultado del script.

**Errores.** Los registros con referencias ocupan una zona fija del marco, puesta a cero al entrar. Si un script falla, se recorre esa zona para liberar lo que tenía. El backend de IL también guarda ahí sus referencias.

**Referencias desde el motor.** El anfitrión las retiene y libera de forma explícita. Si la liberación llega desde otro hilo, como el del GC de .NET, se encola hasta que actúe el hilo de la instancia.

## Bytecode y VM

Instrucciones de 8 bytes, con un código de 16 bits y tres operandos de 16 bits, sobre registros. El compilador elige la instrucción según el tipo (`AddI32`, `AddF32`, `AddVec3`…), así que la VM no comprueba tipos.

**Medido**: un bucle entero de 5 instrucciones, fusionando comparación y salto, en un Ryzen 7 9800X3D con .NET 10.0.16.

| Técnica | ns por vuelta | Frente a C# |
|---|---:|---:|
| C# directo | 0,39 | 1,0× |
| Traducido a IL | 0,39 | 1,0× |
| VM con `switch` | 2,99 | 7,7× |
| VM con `switch`, sin fusionar | 3,69 | 9,4× |
| VM con punteros a función | 8,12 | 20,8× |
| VM con punteros a función, sin fusionar | 10,17 | 26,0× |

Conclusiones:

- La VM será un único bucle con `switch`.
- Fusionar instrucciones frecuentes compensa: ahorra un 19 % en este bucle.
- El backend de IL puede igualar a C# en código numérico.

Es un bucle mínimo, con solo 8 códigos de operación, sin límites de instrucciones ni accesos a memoria, y medido solo en CoreCLR. Un `switch` con cientos de casos puede comportarse peor, así que habrá que repetir la medida con la VM real, en NativeAOT y en IL2CPP. Falta también la comparación con Lua y GDScript, que necesita programas de prueba en Thrud.

## Frontera con el motor

1. **Bindings generados.** Un generador de código crea por cada función expuesta un adaptador estático que lee los argumentos directamente del marco de registros. Sin reflexión ni `object[]`.
2. **Resueltos al cargar.** Cada importación se enlaza por nombre y firma una sola vez. Después, llamar es saltar a un puntero a función por índice. Si falta una función, el script no carga.
3. **Por lotes.** La API ofrecerá operaciones sobre vistas de memoria (`posiciones[i] += velocidades[i] * dt`), con un solo cruce para muchos objetos.
4. **Entrada por lotes.** El motor llama una vez por frame y tipo de script, no una vez por objeto.

## Mismo resultado en los tres backends

Los puntos donde C#, IL y C++ pueden diferir se fijan en el lenguaje:

- Enteros en complemento a dos, con desbordamiento circular y desplazamientos enmascarados.
- Dividir un entero entre cero, o `MinValue` entre -1, produce un error de Thrud.
- Convertir de coma flotante a entero satura, y `NaN` da 0.
- `f32` se calcula en 32 bits. `a * b + c` no se convierte en FMA salvo que el script lo pida.
- El orden de evaluación es de izquierda a derecha.
- Los accesos a arrays siempre comprueban límites, salvo que el compilador demuestre que sobran.

Seno, coseno y similares pueden variar entre plataformas. Si hace falta que coincidan bit a bit, por ejemplo para multijugador determinista, necesitarán implementación propia.

Cada programa de prueba se ejecutará en los tres backends y se comparará el resultado, los errores incluidos.

## Seguridad

Una VM que no comprueba tipos se puede corromper con bytecode manipulado. De ahí las reglas:

- Los mods se distribuyen **como código fuente** y se compilan al cargarlos. Si se admite bytecode externo, pasa antes por un verificador que comprueba tipos, registros, saltos e importaciones.
- Un script solo ve las importaciones que el juego le concede. No hay acceso a .NET, archivos ni red.
- **Instrucciones:** contador descontado por bloque, en los saltos hacia atrás y en las llamadas. La VM y el IL cuentan igual.
- **Memoria:** cada instancia tiene su propio espacio con un máximo. Al cerrarla se libera entero.
- **Recursión:** límite de profundidad y de pila no administrada.
- La memoria se entrega siempre a cero, para no filtrar datos de otro script.

El aislamiento es dentro del proceso: un fallo de la VM o de un binding puede comprometerlo. El verificador y los bindings necesitarán pruebas con entradas aleatorias.

## Orden de trabajo

1. Especificar el lenguaje mínimo: enteros, flotantes, booleanos, structs, funciones y control de flujo.
2. Compilarlo hasta la VM y medirlo contra Lua y C#.
3. **Prototipo en los dos motores:** el mismo script mueve miles de objetos en Godot y en Unity, también con IL2CPP. Se mide el coste de cruzar la frontera y se corrige el diseño antes de ampliar el lenguaje.
4. Añadir la IL y los tests de comparación entre backends.
5. Generador de bindings.
6. Arrays, strings y clases, con conteo de referencias.
7. Generación de C#, carga de mods y herramientas de editor en cada motor.

## Decisiones pendientes

### Sintaxis

Queda por elegir el estilo: cercano a C#, a Rust o Swift, o por indentación como GDScript. No afecta a la arquitectura, pero sí al primer paso del orden de trabajo.
