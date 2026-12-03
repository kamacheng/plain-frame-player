import { spawn, type ChildProcess } from 'node:child_process'
import net from 'node:net'
import { EventEmitter } from 'node:events'

export interface MpvStartOptions {
  wid?: number
  extraArgs?: string[]
  observe?: boolean
}

const OBSERVED_PROPS = [
  'pause',
  'seeking',
  'time-pos',
  'duration',
  'volume',
  'mute',
  'speed',
  'filename',
  'media-title',
  'eof-reached',
  'path',
  'video-params/aspect',
  'video-out-params/aspect',
  'track-list',
  'aid',
  'sid',
  'audio-delay',
  'sub-delay',
  'sub-pos',
  'sub-scale',
  'container-fps',
  'estimated-frame-count',
  'estimated-frame-number',
  'video-params/gamma',
  'video-params/w',
  'video-params/h',
  'audio-codec-name',
  'audio-params/channel-count'
] as const

export class MpvController extends EventEmitter {
  private proc: ChildProcess | null = null
  private socket: net.Socket | null = null
  private readonly pipePath: string
  private buffer = ''
  private reqId = 1
  private pending = new Map<number, { resolve: (v: unknown) => void; reject: (e: Error) => void }>()
  private connected = false
  private observeProps = true
  private shuttingDown = false

  constructor(
    private readonly mpvPath: string,
    pipeName = `plain-frame-mpv-${process.pid}`
  ) {
    super()
    this.pipePath = `\\\\.\\pipe\\${pipeName}`
  }

  start(opts: MpvStartOptions = {}): void {
    this.shuttingDown = false
    const args = [
      '--no-config',
      '--idle=yes',
      '--keep-open=yes',
      '--no-osc',
      '--no-osd-bar',
      '--osc=no',
      '--vo=gpu-next',
      '--hwdec=auto',
      '--force-seekable=yes',
      '--demuxer-lavf-buffersize=131072',
      '--volume-max=100',
      '--focus-on=never',
      '--window-dragging=no',
      '--input-cursor=no',
      '--input-default-bindings=no',
      '--input-vo-keyboard=no',
      `--input-ipc-server=${this.pipePath}`
    ]
    this.observeProps = opts.observe !== false
    if (opts.extraArgs) args.push(...opts.extraArgs)
    if (opts.wid != null) args.push(`--wid=${opts.wid}`)

    this.proc = spawn(this.mpvPath, args, { stdio: ['ignore', 'pipe', 'pipe'] })
    // Always drain stdout so the OS pipe buffer never fills and stalls mpv.
    this.proc.stdout?.on('data', () => {})
    this.proc.stderr?.on('data', d => this.emit('log', String(d)))
    this.proc.on('exit', code => {
      this.connected = false
      this.emit('exit', code)
    })
    this.proc.on('error', err => this.emit('error', err))

    this.connectWithRetry()
  }

  private connectWithRetry(attempt = 0): void {
    if (this.shuttingDown) return
    const sock = net.connect({ path: this.pipePath })
    sock.on('connect', () => {
      this.socket = sock
      this.connected = true
      this.emit('connected')
      if (this.observeProps) {
        let id = 1
        for (const prop of OBSERVED_PROPS) {
          this.rawCommand({ command: ['observe_property', id++, prop] })
        }
      }
    })
    sock.on('data', d => this.onData(d))
    sock.on('error', () => {
      sock.destroy()
      if (this.shuttingDown) return
      if (attempt < 120) {
        setTimeout(() => this.connectWithRetry(attempt + 1), 80)
      } else {
        this.emit('error', new Error('Could not connect to mpv IPC pipe'))
      }
    })
    sock.on('close', () => {
      if (this.connected) {
        this.connected = false
        this.emit('disconnected')
      }
    })
  }

  private onData(chunk: Buffer): void {
    this.buffer += chunk.toString('utf8')
    let nl: number
    while ((nl = this.buffer.indexOf('\n')) !== -1) {
      const line = this.buffer.slice(0, nl).trim()
      this.buffer = this.buffer.slice(nl + 1)
      if (!line) continue
      let msg: Record<string, unknown>
      try {
        msg = JSON.parse(line)
      } catch {
        continue
      }
      if (msg.event === 'property-change') {
        this.emit('property', msg.name, msg.data)
      } else if (typeof msg.event === 'string') {
        this.emit('mpv-event', msg.event, msg)
      } else if (typeof msg.request_id === 'number' && this.pending.has(msg.request_id)) {
        const p = this.pending.get(msg.request_id)!
        this.pending.delete(msg.request_id)
        if (msg.error && msg.error !== 'success') p.reject(new Error(String(msg.error)))
        else p.resolve(msg.data)
      }
    }
  }

  private rawCommand(payload: object): void {
    if (!this.socket || this.socket.destroyed) return
    try {
      this.socket.write(JSON.stringify(payload) + '\n')
    } catch {
      /* ignore write errors on teardown */
    }
  }

  command(command: unknown[]): Promise<unknown> {
    return new Promise((resolve, reject) => {
      if (!this.socket || this.socket.destroyed) {
        reject(new Error('mpv not connected'))
        return
      }
      const request_id = this.reqId++
      this.pending.set(request_id, { resolve, reject })
      this.rawCommand({ command, request_id })
      setTimeout(() => {
        if (this.pending.has(request_id)) {
          this.pending.delete(request_id)
          reject(new Error('mpv command timeout'))
        }
      }, 5000)
    })
  }

  setProperty(name: string, value: unknown): void {
    this.rawCommand({ command: ['set_property', name, value] })
  }

  loadFile(filePath: string): void {
    this.rawCommand({ command: ['loadfile', filePath, 'replace'] })
  }

  stop(): Promise<unknown> {
    return this.command(['stop']).catch(() => {})
  }

  quit(): void {
    this.shuttingDown = true
    try {
      this.rawCommand({ command: ['quit'] })
    } catch {
      /* ignore */
    }
    this.socket?.destroy()
    this.proc?.kill()
    this.proc = null
    this.socket = null
    this.connected = false
  }

  get isConnected(): boolean {
    return this.connected
  }
}
