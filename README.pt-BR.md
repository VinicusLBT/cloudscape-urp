# Cloudscape URP ☁️

**Céu procedural e nuvens volumétricas em tempo real para Unity 6 URP.**

<p align="center">
  <img src="Documentation~/media/sunlit-clouds.jpg" alt="Nuvens volumétricas procedurais com o sol iluminando uma abertura" width="100%">
</p>

<p align="center"><em>Renderização real do Cloudscape URP em uma cena independente do Unity.</em></p>

[English](README.md) · [Instalação](#instalação) · [Notas técnicas](Documentation~/technical-notes.md) · [Licença MIT](LICENSE)

## 24 horas em 23 segundos

<p align="center">
  <img src="Documentation~/media/cloudscape-timelapse.gif" alt="Timelapse animado, em loop, do ciclo completo de dia e noite" width="640">
</p>

<p align="center"><a href="Documentation~/media/cloudscape-timelapse.mp4"><strong>Assista ou baixe o MP4</strong></a></p>

## Galeria

| **Contraluz da manhã** | **Luz do dia** |
| :---: | :---: |
| ![Luz solar contornando as nuvens](Documentation~/media/backlit-sunrise.jpg) | ![Formações de nuvens volumétricas durante o dia](Documentation~/media/daylight.jpg) |
| **Hora dourada** | **Noite** |
| ![Sol entre as nuvens ao entardecer](Documentation~/media/golden-hour.jpg) | ![Nuvens volumétricas sob as estrelas](Documentation~/media/night.jpg) |

<sub>Renderizações reais do Unity. O timelapse mostra o ciclo completo de dia e noite; as imagens destacam a interação da luz solar com as nuvens.</sub>

## Nuvens que se formam e evoluem, não um cenário estático

**O diferencial do Cloudscape é construir o céu a partir de um campo de densidade tridimensional que evolui, em vez de posicionar imagens individuais de nuvens ou simplesmente deslocar uma textura plana.** O sistema se inspira na morfologia das nuvens naturais:

- **Formação e aglomeração:** um campo de clima determina onde as nuvens aparecem e quanto do céu ocupam. O ruído 3D em grande escala cria massas agrupadas e espaços entre elas; perfis de densidade conforme a altitude definem suas bases e seus topos.
- **Contornos orgânicos e evolução:** detalhes de erosão recortam as massas, enquanto o vento e a turbulência deslocam e deformam as formações ao longo do tempo. A proposta é ter bordas irregulares, volumes arredondados e agrupamentos variados, sem silhuetas uniformes e repetitivas.
- **Iluminação ao longo do dia:** a renderização amostra a densidade através da camada de nuvens para aproximar a absorção e o espalhamento da luz. Do amanhecer ao entardecer, as mesmas formações respondem às mudanças de direção da luz solar e de cor do céu, com sombras derivadas da própria densidade das nuvens.

Esses recursos compõem um céu visualmente dinâmico, inspirado na natureza, sem pretender simular fisicamente a microfísica das nuvens ou a dinâmica dos fluidos.

## Como nasceu

Desenvolvi este sistema para o meu jogo, **FreengiWars**, buscando um céu que não parecesse apenas uma textura. Queria nuvens que tivessem a sensação de massa e volume que vemos na natureza: formações que se aglomeram, mudam com o vento, têm contornos irregulares e respondem à luz do sol conforme o horário. Gostei muito do resultado obtido no jogo e decidi preparar uma versão independente para compartilhar gratuitamente com outros desenvolvedores.

A direção visual foi inspirada em **Red Dead Redemption 2**, **GTA VI** e, principalmente, **Death Stranding 2**. Busquei referências no comportamento e na formação das nuvens naturais, na forma como elas se agrupam, na diferença entre suas camadas e na interação com a luz. O código implementa uma interpretação visual desses fenômenos, com densidade procedural em três dimensões, erosão das bordas, perfis de altitude, cobertura variável e movimento do campo de nuvens pelo vento.

É uma implementação própria para Unity, baseada também nas técnicas divulgadas publicamente pela Guerrilla nas palestras sobre Nubis. Não contém código ou assets proprietários dos jogos que serviram de referência, não utiliza o motor Decima e não pretende ser uma simulação meteorológica completa.

## Recursos

- Nuvens volumétricas com marcha de raios, ruído 3D e diferentes perfis de densidade.
- Cobertura e tipos de nuvem orientados por um mapa procedural de clima.
- Iluminação direcional, extinção e aproximação de espalhamento da luz.
- Movimento pelo vento, deformação e erosão da silhueta.
- Reprojeção temporal em meia resolução para reduzir o custo de renderização.
- Sombras das nuvens no terreno e céu procedural com sol, lua, estrelas e ciclo diário.
- Três níveis de qualidade e modo procedural sem volume para máquinas mais limitadas.

## Instalação

1. Abra um projeto Unity 6000.3 com URP 17.3.0 e Render Graph ativado.
2. No Package Manager, selecione Add package from disk e aponte para o package.json deste repositório.
3. Adicione Cloudscape Controller a um objeto vazio e atribua uma Directional Light. A câmera deve ser perspectiva, Base, MainCamera e desenhar o Skybox.
4. Use a opção Cloudscape → Create Preview Scene para montar uma cena de teste.
5. Entre em Play e aguarde a geração dos campos de ruído. Ajuste cobertura, chuva, névoa, vento, hora e qualidade.

## Compatibilidade e limitações

O Cloudscape URP foi testado no Unity **6000.3.26f1** com **URP 17.3.0**, Render Graph e Direct3D 11, utilizando gráficos integrados AMD Radeon. Os modos volumétrico e procedural foram renderizados com sucesso no Unity Editor.

- Projetado para câmeras em perspectiva abaixo da camada de nuvens, com um controlador e uma câmera principal ativos.
- As sondas de reflexão utilizam o modo procedural. Câmeras ortográficas, empilhamento de câmeras, XR, mobile e outros pipelines não são suportados ou ainda não foram validados.
- Sol e Lua seguem uma aproximação astronômica com parâmetros iniciais fixos. A iluminação inclui espalhamento da luz e contornos iluminados, mas não feixes atmosféricos separados.

Consulte as [notas técnicas](Documentation~/technical-notes.md) e os [resultados dos testes](Documentation~/validation.md). As referências científicas estão no [README em inglês](README.md).

## Licença

Cloudscape URP está sob a [licença MIT](LICENSE), copyright © 2026 Vinicius Bittencourt. A licença se aplica apenas ao pacote independente, não ao jogo FreengiWars nem a software ou assets de terceiros.
