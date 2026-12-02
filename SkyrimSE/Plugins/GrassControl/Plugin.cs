using System;
using System.Collections.Generic;
using System.Linq;
using System.Text;
using System.Threading.Tasks;
using NetScriptFramework;
using NetScriptFramework.SkyrimSE;

namespace GrassControl
{
    public sealed class GrassControlPlugin : Plugin
    {
        public override string Key
        {
            get
            {
                return "grasscontrol";
            }
        }

        public override string Name
        {
            get
            {
                return "Grass Control";
            }
        }

        public override string Author
        {
            get
            {
                return "meh321";
            }
        }

        public override int Version
        {
            get
            {
                return 18;
            }
        }

        internal Settings Settings
        {
            get;
            private set;
        }
        
        internal RaycastHelper Cache
        {
            get;
            private set;
        }

        private static Profiler profiler;
        
        private static IntPtr addr_MaxGrassPerTexture;

        internal static Settings _settingsInstance;

        private static int _did_mainMenu = 0;

        protected override bool Initialize(bool loadedAny)
        {
            this.init();

            return true;
        }
        
        private void init()
        {
            this.Settings = new Settings();
            _settingsInstance = this.Settings;
            this.Settings.RayCastCollisionLayers = string.Join(" ", new CollisionLayers[]
            {
                //CollisionLayers.Unidentified,
                CollisionLayers.Static, // most world objects like house, stairs, crates
                CollisionLayers.AnimStatic,
                //CollisionLayers.Transparent, // very thin static? projectiles do not collide
                //CollisionLayers.Clutter, // misc objects like brooms, pots
                //CollisionLayers.Trees, // all flora! not only trees but bushes and plants too
                //CollisionLayers.Props, // signs, chains, flags
                //CollisionLayers.Water,
                CollisionLayers.Terrain, // terrain object like rock, boulder and mountain
                //CollisionLayers.Ground, // actual terrain height map, we do NOT want this
                CollisionLayers.DebrisLarge,
                //CollisionLayers.TransparentSmall,
                //CollisionLayers.TransparentSmallAnim,
                //CollisionLayers.InvisibleWall,
                CollisionLayers.StairHelper,
            }.Select(q => ((int)q).ToString()));
            this.Settings.Load();

            // Only the grass type limit is ported for this exact game build.
            var gameVersion = NetScriptFramework.Main.Game.GameVersion;
            if (gameVersion.Count == 4 && gameVersion[0] == 1 && gameVersion[1] == 7 &&
                gameVersion[2] == 104 && gameVersion[3] == 0)
            {
                this.Initialize_1_7_104();
                return;
            }
            
            if (this.Settings.UseGrassCache && new System.IO.FileInfo(GidFileGenerationTask.ProgressFilePath).Exists)
            {
                GidFileGenerationTask.apply();

                Events.OnMainMenu.Register(e =>
                {
                    _did_mainMenu = 1;
                }, 5000, 1);

                Events.OnFrame.Register(e =>
                {
                    if (_did_mainMenu == 0)
                        return;

                    if (_did_mainMenu == 1)
                        _did_mainMenu++;
                    else if(_did_mainMenu == 2)
                    {
                        _did_mainMenu++;

                        GidFileGenerationTask.cur_state = 1;

                        GidFileGenerationTask._lastDidSomething = Environment.TickCount;
                        var t = new System.Threading.Thread(GidFileGenerationTask.run_freeze_check);
                        t.Start();

                        var gf = new GidFileGenerationTask();
                    }
                });

                this.Settings.ExtendGrassDistance = false;
            }

            if (this.Settings.ProfilerReport)
            {
                profiler = new Profiler();

                // Track when console is opened.
                {
                    var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(50177, 0, 0, "40 53 48 83 EC 20");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 6,
                        ReplaceLength = 6,
                        Before = ctx =>
                        {
                            var p = profiler;
                            if (p != null)
                                p.Report();
                        }
                    });
                }

                // Track the time taken in create grass function.
                {
                    // 4D10
                    var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15204, 0, 0, "48 8B C4 4C 89 40 18");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 7,
                        ReplaceLength = 7,
                        Before = ctx =>
                        {
                            var p = profiler;
                            if (p != null)
                                p.Begin();
                        }
                    });

                    // 5923
                    addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15204, 0x5923 - 0x4D10, 0, "48 81 C4 F0 08 00 00");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 7,
                        ReplaceLength = 7,
                        Before = ctx =>
                        {
                            var p = profiler;
                            if (p != null)
                                p.End();
                        }
                    });
                }
            }

            if (this.Settings.RayCast)
            {
                Events.OnMainMenu.Register(e =>
                {
                    string formsStr = this.Settings.RayCastIgnoreForms;
                    var cachedList = CachedFormList.TryParse(formsStr, "GrassControl", "RayCastIgnoreForms", false, true);
                    if (cachedList != null && cachedList.All.Count == 0)
                        cachedList = null;

                    this.Cache = new RaycastHelper(this.Version, this.Settings.RayCastHeight, this.Settings.RayCastDepth, this.Settings.RayCastCollisionLayers, cachedList);
                }, 0, 1);

                var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15212, 0x723A - 0x6CE0, 0, "F3 0F 10 75 B8");

                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 5,
                    ReplaceLength = 5,
                    Before = ctx =>
                    {
                        var land = MemoryObject.FromAddress<TESObjectLAND>(ctx.SI);
                        float x = Memory.ReadFloat(ctx.SP + 0x40);
                        float y = Memory.ReadFloat(ctx.SP + 0x44);
                        float z = ctx.XMM7f;

                        if (land != null)
                        {
                            var cache = this.Cache;
                            if (cache != null && !cache.CanPlaceGrass(land.ParentCell, land, x, y, z))
                            {
                                ctx.Skip();
                                ctx.IP = ctx.IP + (0x661 - 0x23F);
                            }
                        }
                    },
                });
            }

            if (this.Settings.SuperDenseGrass)
            {
                // Make amount big.
                {
                    var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0xAE5 - 0x890, 0, "C1 E1 07");
                    int mode = Math.Max(0, Math.Min(12, this.Settings.SuperDenseMode));
                    if (mode != 7)
                        Memory.WriteUInt8(addr + 2, (byte)mode, true);
                }
            }

            if(this.Settings.ExtendGrassCount)
            {
                // Create more grass shapes if one becomes full.
                {
                    var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15220, 0x433 - 0x3C0, 0, "0F 84");
                    Memory.WriteNop(addr, 6);

                    addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15214, 0x960 - 0x830, 0, "48 39 18 74 0A");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 0,
                        ReplaceLength = 5,
                        Before = ctx =>
                        {
                            if (Memory.ReadPointer(ctx.AX) == ctx.BX)
                            {
                                var shapePtr = Memory.ReadPointer(ctx.AX + 8);
                                if (shapePtr != IntPtr.Zero)
                                {
                                    shapePtr = Memory.ReadPointer(shapePtr);
                                    if (shapePtr != IntPtr.Zero)
                                    {
                                        int hasSize = Memory.ReadInt32(shapePtr + 0x190) * Memory.ReadInt32(shapePtr + 0x194) * 2;
                                        if (hasSize < 0x20000)
                                            ctx.IP = ctx.IP + (0xF - 5);
                                    }
                                }
                            }
                        },
                    });
                }

                // Fix bug related to coordinates which causes game to want to put all grass into 1 or 2 shapes.
                // This can't work, there's more places in game where game expects it to be * 12 :(
                /*{
                    // 1401B4D10
                    // 1401B4E0D
                    // 1401B4E3C
                    var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15204, 0xE0D - 0xD10, 0, "B8 AB AA AA 2A");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 0,
                        ReplaceLength = (0x3C - 0xD),
                        Before = ctx =>
                        {
                            Memory.WriteInt32(ctx.SP + (0x928 - 0x8B8), Memory.ReadInt32(ctx.SP + (0x928 - 0x8E8)));
                            Memory.WriteInt32(ctx.BP - 0x60, Memory.ReadInt32(ctx.SP + (0x928 - 0x8EC)));
                        },
                    });

                    // 1401B5940
                    // 1401B59C8
                    // 1401B59FD
                    addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15205, 0xC8 - 0x40, 0, "B8 AB AA AA 2A");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 0,
                        ReplaceLength = (0xFD - 0xC8),
                        Before = ctx =>
                        {
                            int what = Memory.ReadInt32(ctx.SP + (0x238 - 0x200));
                            Memory.WriteInt32(ctx.SP + (0x238 - 0x1E4), what);
                            ctx.R15 = new IntPtr(what);

                            Memory.WriteInt32(ctx.SP + (0x238 - 0x1E8), Memory.ReadInt32(ctx.SP + (0x238 - 0x1FC)));
                        },
                    });

                    // 1401B6200
                    // 1401B6252
                    // 1401B6282
                    addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15206, 0x52, 0, "B8 AB AA AA 2A");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 0,
                        ReplaceLength = (0x82 - 0x52),
                        Before = ctx =>
                        {
                            int what = Memory.ReadInt32(ctx.SP + (0x318 - 0x2E4));
                            Memory.WriteInt32(ctx.SP + (0x318 - 0x2DC), what);
                            ctx.BX = new IntPtr(what);

                            what = Memory.ReadInt32(ctx.SP + (0x318 - 0x2E8));
                            Memory.WriteInt32(ctx.SP + (0x318 - 0x2D4), what);
                            ctx.SI = new IntPtr(what);
                        },
                    });

                    // Fixup coordinates when it's making the shape later.
                    // 1401B7830
                    // 1401B7F04
                    // 1401B7F17
                    addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15214, 0xF04 - 0x830, 0, "8D 04 40 C1 E0 0E");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 0,
                        ReplaceLength = 0x11 - 4,
                        Before = ctx =>
                        {
                            ctx.XMM1f = (float)((double)ctx.AX.ToInt32Safe() * 4096.0);
                        },
                    });
                    addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15214, 0xF17 - 0x830, 0, "8D 04 40 C1 E0 0E");
                    Memory.WriteHook(new HookParameters()
                    {
                        Address = addr,
                        IncludeLength = 0,
                        ReplaceLength = 0x24 - 0x17,
                        Before = ctx =>
                        {
                            ctx.XMM0f = (float)((double)ctx.AX.ToInt32Safe() * 4096.0);
                        },
                    });
                }*/
            }

            if(this.Settings.UseGrassCache)
                GidFileCache.FixFileFormat();

            if (this.Settings.ExtendGrassDistance)
                DistantGrass.ReplaceGrassGrid(this.Settings.WriteDebugMessages, this.Settings.OnlyLoadFromCache);

            if(this.Settings.EnsureMaxGrassTypesPerTextureSetting > 0)
            {
                addr_MaxGrassPerTexture = NetScriptFramework.Main.GameInfo.GetAddressOf(501615);

                var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(18342, 0xD63 - 0xCF0, 0, "44 8B 25");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 7,
                    Before = ctx =>
                    {
                        int max = Math.Max(this.Settings.EnsureMaxGrassTypesPerTextureSetting, Memory.ReadInt32(addr_MaxGrassPerTexture + 8));
                        ctx.R12 = new IntPtr(max);
                    },
                });
            }

            if(this.Settings.OverwriteGrassDistance >= 0.0f)
            {
                var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(528751, 0, 0, "F3 0F 10 05");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM0f = this.Settings.OverwriteGrassDistance;
                    }
                });

                addr = NetScriptFramework.Main.GameInfo.GetAddressOf(528751, 0xC10 - 0xBE0, 0, "F3 0F 10 15");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM2f = this.Settings.OverwriteGrassDistance;
                    }
                });

                addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15210, 0xBD - 0xA0, 0, "F3 0F 10 05");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM0f = this.Settings.OverwriteGrassDistance;
                    },
                });

                addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x4B1B - 0x4890, 0, "F3 0F 10 15");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM2f = this.Settings.OverwriteGrassDistance;
                    }
                });

                addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x4AF3 - 0x4890, 0, "F3 0F 58 05");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM0f += this.Settings.OverwriteGrassDistance;
                    }
                });

                addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x49F7 - 0x4890, 0, "F3 0F 10 05");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM0f = this.Settings.OverwriteGrassDistance;
                    }
                });
            }

            if(this.Settings.OverwriteGrassFadeRange >= 0.0f)
            {
                var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0xAEB - 0x890, 0, "F3 0F 10 05");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM0f = this.Settings.OverwriteGrassFadeRange;
                    }
                });

                addr = NetScriptFramework.Main.GameInfo.GetAddressOf(528751, 0xB, 0, "F3 0F 58 05");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8,
                    Before = ctx =>
                    {
                        ctx.XMM0f += this.Settings.OverwriteGrassFadeRange;
                    }
                });
            }

            if(this.Settings.OverwriteMinGrassSize >= 0)
            {
                var addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x4B4E - 0x4890, 0, "66 0F 6E 05");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8 + 3,
                    Before = ctx =>
                    {
                        ctx.XMM0f = Math.Max(1, this.Settings.OverwriteMinGrassSize);
                    }
                });

                addr = NetScriptFramework.Main.GameInfo.GetAddressOf(15212, 0x6DBB - 0x6CE0, 0, "66 0F 6E 0D");
                Memory.WriteHook(new HookParameters()
                {
                    Address = addr,
                    IncludeLength = 0,
                    ReplaceLength = 8 + 3,
                    Before = ctx =>
                    {
                        ctx.XMM1f = Math.Max(1, this.Settings.OverwriteMinGrassSize);
                    }
                });
            }

            if(this.Settings.ExtendGrassDistance)
            {
                if(!this.Settings.UseGrassCache || !this.Settings.OnlyLoadFromCache)
                {
                    NetScriptFramework.SkyrimSE.Events.OnMainMenu.Register(e =>
                    {
                        warn_extend_without_cache();
                    }, 0, 1);
                }
            }
        }

        private int didLogGrassTypeLimit;
        private int didLogMinSizeConstructor;
        private int didLogMinSizePatch;
        private int didLogRaycastEntry;
        private int didLogRaycastRejected;
        private int didLogExtendedReuse;
        private int didLogExtendedCapacity;
        private int didLogFadeDistance;
        private int didLogFadeRange;

        private void Initialize_1_7_104()
        {
            if (NetScriptFramework.Main.Log != null)
                NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: EnsureMaxGrassTypesPerTextureSetting, SuperDenseGrass, OverwriteMinGrassSize, RayCast, ExtendGrassCount, fade overrides, ProfilerReport and normal-distance caching are available; other features are not yet ported.");
            // State explicitly which requested legacy options are unavailable;
            // otherwise their settings can appear to have taken effect.
            if (NetScriptFramework.Main.Log != null)
            {
                if (this.Settings.ExtendGrassDistance)
                {
                    if (!DistantGrass.TryInitialize_1_7_104(this.Settings) &&
                        NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: ExtendGrassDistance preflight did not install; no hooks were written.");
                }
            }
            if (this.Settings.SuperDenseGrass)
            {
                int mode = Math.Max(0, Math.Min(12, this.Settings.SuperDenseMode));
                if (mode != 7)
                {
                    // This changes a constructor instruction, so it must run before
                    // the manager has been initialized.
                    var manager = NetScriptFramework.Main.GameInfo.GetAddressOf(514292);
                    if (Memory.ReadPointer(manager) != IntPtr.Zero)
                    {
                        if (NetScriptFramework.Main.Log != null)
                            NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: SuperDenseGrass was skipped because the grass manager already exists.");
                    }
                    else
                    {
                        var denseSite = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x258, 0, "C1 E1 07 89 4E 78");
                        Memory.WriteUInt8(denseSite + 2, (byte)mode, true);
                        if (NetScriptFramework.Main.Log != null)
                            NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: SuperDenseGrass constructor patch installed with mode " + mode + ".");
                    }
                }
            }

            if (this.Settings.OverwriteGrassDistance >= 0.0f || this.Settings.OverwriteGrassFadeRange >= 0.0f)
                this.InitializeFadeOverrides_1_7_104();

            bool cacheReady = this.Settings.UseGrassCache && GidFileCache.FixFileFormat_1_7_104();

            // PREGENERATION INTEGRATION POINT (1.7.104.0).
            // TryStart performs a read-only preflight. It returns false while
            // Pregeneration_1_7_104.LifecycleVerified is false and logs every
            // missing lifecycle contract; it installs no native hooks and
            // touches no cache or progress files. Do not bypass the preflight
            // or move this call before the UseGrassCache cache setup.
            if (this.Settings.UseGrassCache &&
                (System.IO.File.Exists("PrecacheGrass.txt") || System.IO.File.Exists("PrecacheGrass.txt.txt")))
                Pregeneration_1_7_104.TryStart(this.Settings, cacheReady);

            if (this.Settings.OnlyLoadFromCache)
            {
                if (cacheReady)
                    this.InitializeLoadOnly_1_7_104();
                else if (NetScriptFramework.Main.Log != null)
                    NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: OnlyLoadFromCache skipped because UseGrassCache is not active.");
            }

            if (this.Settings.ProfilerReport)
                this.InitializeProfiler_1_7_104();

            if (this.Settings.ExtendGrassCount)
                this.InitializeExtendedGrassCount_1_7_104();

            if (this.Settings.RayCast)
                this.InitializeRaycast_1_7_104();

            if (this.Settings.OverwriteMinGrassSize >= 0)
                this.InitializeMinGrassSize_1_7_104();

            if (this.Settings.EnsureMaxGrassTypesPerTextureSetting <= 0)
                return;

            addr_MaxGrassPerTexture = NetScriptFramework.Main.GameInfo.GetAddressOf(501615);
            // GatherGrassParams: mov edi, dword ptr [iMaxGrassTypesPerTexure:Grass].
            // EDI is copied to the stack and used as the grass-type loop limit.
            var site = NetScriptFramework.Main.GameInfo.GetAddressOf(18342, 0x68, 0, "8B 3D 0A BD DC 01");
            Memory.WriteHook(new HookParameters()
            {
                Address = site,
                IncludeLength = 0,
                ReplaceLength = 6,
                Before = ctx =>
                {
                    int original = Memory.ReadInt32(addr_MaxGrassPerTexture + 8);
                    int limit = Math.Max(this.Settings.EnsureMaxGrassTypesPerTextureSetting, original);
                    ctx.DI = new IntPtr(limit);
                    if (System.Threading.Interlocked.Exchange(ref this.didLogGrassTypeLimit, 1) == 0 && NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: grass types per texture limit " + original + " -> " + limit + ".");
                }
            });
        }

        private void AddFadeHook_1_7_104(List<KeyValuePair<IntPtr, Action<CPURegisters>>> hooks,
            IntPtr address, Action<CPURegisters> replace, bool distance)
        {
            hooks.Add(new KeyValuePair<IntPtr, Action<CPURegisters>>(address, ctx =>
            {
                replace(ctx);
                bool first = distance
                    ? System.Threading.Interlocked.Exchange(ref this.didLogFadeDistance, 1) == 0
                    : System.Threading.Interlocked.Exchange(ref this.didLogFadeRange, 1) == 0;
                if (first && NetScriptFramework.Main.Log != null)
                    NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: " +
                        (distance ? "grass distance" : "grass fade range") + " override callback reached.");
            }));
        }

        private void InitializeFadeOverrides_1_7_104()
        {
            var managerAddress = NetScriptFramework.Main.GameInfo.GetAddressOf(514292);
            if (Memory.ReadPointer(managerAddress) != IntPtr.Zero)
            {
                if (NetScriptFramework.Main.Log != null)
                    NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: fade overrides skipped because the grass manager already exists.");
                return;
            }

            float distance = this.Settings.OverwriteGrassDistance;
            float range = this.Settings.OverwriteGrassFadeRange;
            var sites = new List<KeyValuePair<IntPtr, Action<CPURegisters>>>();
            if (distance >= 0.0f)
            {
                // Preflight every selected instruction before installing any hook.
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x164, 0, "F3 0F 10 05 8C 2A E7 01"), ctx => ctx.XMM0f = distance, true);
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x266, 0, "F3 0F 58 05 8A 29 E7 01"), ctx => ctx.XMM0f += distance, true);
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x296, 0, "F3 0F 5D 15 5A 29 E7 01"), ctx => ctx.XMM2f = MinSseOperand(ctx.XMM2f, distance), true);
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(15210, 0x1D, 0, "F3 0F 10 05 A3 07 E7 01"), ctx => ctx.XMM0f = distance, true);
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(528751, 0, 0, "F3 0F 10 05 80 07 E7 01"), ctx => ctx.XMM0f = distance, true);
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(528751, 0x3B, 0, "F3 0F 5D 15 45 07 E7 01"), ctx => ctx.XMM2f = MinSseOperand(ctx.XMM2f, distance), true);
            }
            if (range >= 0.0f)
            {
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x25E, 0, "F3 0F 10 05 AA 29 E7 01"), ctx => ctx.XMM0f = range, false);
                AddFadeHook_1_7_104(sites, NetScriptFramework.Main.GameInfo.GetAddressOf(528751, 0x0B, 0, "F3 0F 58 05 8D 07 E7 01"), ctx => ctx.XMM0f += range, false);
            }
            foreach (var site in sites)
                Memory.WriteHook(new HookParameters() { Address = site.Key, IncludeLength = 0, ReplaceLength = 8, Before = site.Value });
            if (NetScriptFramework.Main.Log != null)
                NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: fade overrides installed; distance=" + distance + ", range=" + range + ".");
        }

        // MINSS selects its second operand for equality or an unordered comparison.
        private static float MinSseOperand(float current, float operand)
        {
            return float.IsNaN(current) || current >= operand ? operand : current;
        }

        private int didLogLoadOnly;

        private void InitializeLoadOnly_1_7_104()
        {
            // The buffer/GID lookups have already completed. Regardless of
            // their result, continue through the shared cell cleanup instead
            // of entering the grass-generation block.
            var branch = NetScriptFramework.Main.GameInfo.GetAddressOf(15204, 0xCA, 0,
                "84 C0 0F 85 BF 0A 00 00");
            var cleanup = NetScriptFramework.Main.GameInfo.GetAddressOf(15204, 0xB91, 0,
                "48 8D 56 38 48 8D 4D 40");
            Memory.WriteHook(new HookParameters()
            {
                Address = branch, IncludeLength = 0, ReplaceLength = 8,
                Before = ctx =>
                {
                    if (System.Threading.Interlocked.Exchange(ref this.didLogLoadOnly, 1) == 0 && NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: load-only branch reached; grass generation skipped.");
                    ctx.IP = cleanup;
                }
            });
            if (NetScriptFramework.Main.Log != null)
                NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: OnlyLoadFromCache installed for normal-distance grass.");
        }

        private void InitializeProfiler_1_7_104()
        {
            // Preflight both the entry and the common normal-return epilogue.
            var entry = NetScriptFramework.Main.GameInfo.GetAddressOf(15204, 0, 0, "48 8B C4 4C 89 40 18");
            var exit = NetScriptFramework.Main.GameInfo.GetAddressOf(15204, 0xC1F, 0, "48 81 C4 F0 08 00 00 41 5F");
            // Check the framework dependencies before modifying native code.
            NetScriptFramework.Main.GameInfo.GetAddressOf(79937);
            NetScriptFramework.Main.GameInfo.GetAddressOf(514178);
            NetScriptFramework.Main.GameInfo.GetAddressOf(67819);
            NetScriptFramework.Main.GameInfo.GetAddressOf(67822);
            NetScriptFramework.Main.GameInfo.GetAddressOf(52050);
            profiler = new Profiler();
            Memory.WriteHook(new HookParameters()
            {
                Address = entry, IncludeLength = 7, ReplaceLength = 7,
                Before = ctx => profiler.Begin()
            });
            Memory.WriteHook(new HookParameters()
            {
                Address = exit, IncludeLength = 7, ReplaceLength = 7,
                Before = ctx => profiler.End()
            });

            // The old reporting function was inlined. Use the framework's
            // main-loop event and report once on a closed-to-open transition.
            bool consoleOpen = false;
            bool firstPoll = true;
            bool menuReady = false;
            int lastPoll = 0;
            Events.OnMainMenu.Register(e => menuReady = true, 0, 1);
            Events.OnFrame.Register(e =>
            {
                if (!menuReady)
                    return;
                int now = Environment.TickCount;
                if (!firstPoll && unchecked(now - lastPoll) < 250)
                    return;
                firstPoll = false;
                lastPoll = now;
                var manager = MenuManager.Instance;
                bool open = manager != null && manager.IsMenuOpen("Console");
                if (open && !consoleOpen)
                    profiler.Report();
                consoleOpen = open;
            });
            if (NetScriptFramework.Main.Log != null)
                NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: profiler hooks installed; reports on console open.");
        }

        private void InitializeExtendedGrassCount_1_7_104()
        {
            // Validate all three paths before writing either patch. The
            // lookup runs while the native grass-manager write lock is held.
            var insertBranch = NetScriptFramework.Main.GameInfo.GetAddressOf(15220, 0x68, 0,
                "0F 84 EA 00 00 00 48 8B 40 10 48 3B 43 10");
            var lookupSite = NetScriptFramework.Main.GameInfo.GetAddressOf(15214, 0x129, 0,
                "48 39 18 74 0A");
            var reuseTarget = NetScriptFramework.Main.GameInfo.GetAddressOf(15214, 0x138, 0,
                "48 8B 40 08 48 89 44 24 40 EB 69");

            Memory.WriteHook(new HookParameters()
            {
                Address = lookupSite,
                IncludeLength = 0,
                ReplaceLength = 5,
                Before = ctx =>
                {
                    if (Memory.ReadPointer(ctx.AX) != ctx.BX)
                        return;
                    var entry = Memory.ReadPointer(ctx.AX + 8);
                    if (entry == IntPtr.Zero)
                        return;
                    var shape = Memory.ReadPointer(entry);
                    if (shape == IntPtr.Zero)
                        return;

                    // Use unsigned 64-bit arithmetic so a corrupt/large count
                    // cannot wrap into an apparently available shape.
                    ulong usedUnits = (ulong)Memory.ReadUInt32(shape + 0x190) * Memory.ReadUInt32(shape + 0x194);
                    if (usedUnits < 0x10000UL)
                    {
                        if (System.Threading.Interlocked.Exchange(ref this.didLogExtendedReuse, 1) == 0 && NetScriptFramework.Main.Log != null)
                            NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: extended-count lookup reused a shape below its limit.");
                        ctx.IP = reuseTarget;
                    }
                    else if (System.Threading.Interlocked.Exchange(ref this.didLogExtendedCapacity, 1) == 0 && NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: extended-count lookup passed a full shape.");
                }
            });
            Memory.WriteNop(insertBranch, 6);
            if (NetScriptFramework.Main.Log != null)
                NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: ExtendGrassCount patches installed.");
        }

        private void InitializeRaycast_1_7_104()
        {
            // FindCollidableRef retains the scene object while resolving its owner.
            // Only resolve this dependency when the ignored-form option is used.
            bool hasIgnoredForms = !string.IsNullOrWhiteSpace(this.Settings.RayCastIgnoreForms);
            IntPtr findCollidableRef = hasIgnoredForms
                ? NetScriptFramework.Main.GameInfo.GetAddressOf(25466, 0, 0, "40 57 48 83 EC 30 48 C7 44 24 20 FE FF FF FF")
                : IntPtr.Zero;

            // Validate the hook and the loop rejection target before installing.
            var raycastSite = NetScriptFramework.Main.GameInfo.GetAddressOf(15212, 0x698, 0, "F3 0F 10 75 A0");
            var rejectedSite = NetScriptFramework.Main.GameInfo.GetAddressOf(15212, 0x529, 0, "F3 44 0F 10 85 70 01 00 00 F3 0F 10 BD 68 01 00 00");
            Events.OnMainMenu.Register(e =>
            {
                CachedFormList ignored = null;
                if (hasIgnoredForms)
                {
                    ignored = CachedFormList.TryParse(this.Settings.RayCastIgnoreForms, "GrassControl", "RayCastIgnoreForms", true, false);
                    if (ignored == null || ignored.All.Count == 0)
                    {
                        if (NetScriptFramework.Main.Log != null)
                            NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: raycasting disabled because no ignored forms resolved.");
                        return;
                    }
                    if (NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: resolved " + ignored.All.Count + " raycast ignored base forms.");
                }
                this.Cache = new RaycastHelper(this.Version, this.Settings.RayCastHeight, this.Settings.RayCastDepth, this.Settings.RayCastCollisionLayers, ignored, findCollidableRef);
            }, 0, 1);
            Memory.WriteHook(new HookParameters()
            {
                Address = raycastSite,
                IncludeLength = 5,
                ReplaceLength = 5,
                Before = ctx =>
                {
                    var land = MemoryObject.FromAddress<TESObjectLAND>(ctx.DI);
                    var cache = this.Cache;
                    if (System.Threading.Interlocked.Exchange(ref this.didLogRaycastEntry, 1) == 0 && NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: raycast hook reached; land=" + (land != null) + ", ready=" + (cache != null) + ".");
                    if (land == null || cache == null)
                        return;

                    float x = Memory.ReadFloat(ctx.SP + 0x68);
                    float y = Memory.ReadFloat(ctx.SP + 0x6C);
                    if (!cache.CanPlaceGrass(land.ParentCell, land, x, y, ctx.XMM7f))
                    {
                        if (System.Threading.Interlocked.Exchange(ref this.didLogRaycastRejected, 1) == 0 && NetScriptFramework.Main.Log != null)
                            NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: raycast rejected a grass placement.");
                        ctx.Skip();
                        ctx.IP = rejectedSite;
                    }
                }
            });
            if (NetScriptFramework.Main.Log != null)
                NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: RayCast hook installed.");
        }

        private void InitializeMinGrassSize_1_7_104()
        {
            var managerAddress = NetScriptFramework.Main.GameInfo.GetAddressOf(514292);
            if (Memory.ReadPointer(managerAddress) != IntPtr.Zero)
            {
                if (NetScriptFramework.Main.Log != null)
                    NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: OverwriteMinGrassSize was skipped because the grass manager already exists.");
                return;
            }

            // Validate both sites before writing either hook. Each replaces a
            // movd and cvtdq2ps with the same full XMM result as a float.
            var sizeCtorSite = NetScriptFramework.Main.GameInfo.GetAddressOf(15202, 0x2B8, 0, "66 0F 6E 05 80 29 E7 01 0F 5B C0");
            var sizePatchSite = NetScriptFramework.Main.GameInfo.GetAddressOf(15212, 0xD4, 0, "66 0F 6E 0D 34 03 E7 01 0F 5B C9");
            Memory.WriteHook(new HookParameters()
            {
                Address = sizeCtorSite,
                IncludeLength = 0,
                ReplaceLength = 11,
                Before = ctx =>
                {
                    ctx.XMM0f = Math.Max(1, this.Settings.OverwriteMinGrassSize);
                    if (System.Threading.Interlocked.Exchange(ref this.didLogMinSizeConstructor, 1) == 0 && NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: minimum grass size constructor override " + Math.Max(1, this.Settings.OverwriteMinGrassSize) + ".");
                }
            });
            Memory.WriteHook(new HookParameters()
            {
                Address = sizePatchSite,
                IncludeLength = 0,
                ReplaceLength = 11,
                Before = ctx =>
                {
                    ctx.XMM1f = Math.Max(1, this.Settings.OverwriteMinGrassSize);
                    if (System.Threading.Interlocked.Exchange(ref this.didLogMinSizePatch, 1) == 0 && NetScriptFramework.Main.Log != null)
                        NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: minimum grass size patch override " + Math.Max(1, this.Settings.OverwriteMinGrassSize) + ".");
                }
            });
            if (NetScriptFramework.Main.Log != null)
                NetScriptFramework.Main.Log.AppendLine("GrassControl 1.7.104.0: OverwriteMinGrassSize hooks installed.");
        }

        private void warn_extend_without_cache()
        {
            var ls = new List<string>();
            ls.Add("Warning!! You have enabled ExtendGrassDistance without using pre-generated grass. This could lead to unstable game. Either disable ExtendGrassDistance or pre-generate grass cache files. In order to use pre-generated grass cache you will need UseGrassCache=True and OnlyLoadFromCache=True");
            ls.Add("Check nexus page of 'No Grass In Objects' mod for more information on how to do this.");
            //ls.Add("This warning won't be shown again next time you start game.");

            try
            {
                var fi = new System.IO.FileInfo("Data/NetScriptFramework/Plugins/GrassControl.warned.txt");
                if (fi.Exists)
                    return;

                using (var sw = fi.CreateText())
                {
                    sw.WriteLine("Dummy file to track whether the following warning was shown:");
                    sw.WriteLine();
                    sw.Write(string.Join(Environment.NewLine + Environment.NewLine, ls));
                }
            }
            catch
            {
                
            }

            GidFileGenerationTask.ShowMessageBox(string.Join("\n\n", ls));
        }
    }
}
