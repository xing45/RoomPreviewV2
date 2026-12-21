using System;
using System.Collections;
using System.Collections.Generic;
using System.IO;
using System.Reflection;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using Il2CppInterop.Runtime;
using Il2CppInterop.Runtime.InteropTypes.Arrays;
using UnityEngine;
using UnityEngine.SceneManagement;

namespace RoomPreview
{
	// Token: 0x02000010 RID: 16
	internal static class P20
	{
		// Token: 0x17000022 RID: 34
		// (get) Token: 0x060002E7 RID: 743 RVA: 0x0003E1E1 File Offset: 0x0003C3E1
		private static bool _p222WinLogged;
		public static void ResetP222Log() { _p222WinLogged = false; }

		public static bool Armed
		{
			get
			{
				return P20._armed;
			}
		}

		// Token: 0x17000023 RID: 35
		// (get) Token: 0x060002E8 RID: 744 RVA: 0x0003E1E8 File Offset: 0x0003C3E8

		// Token: 0x17000024 RID: 36
		// (get) Token: 0x060002E9 RID: 745 RVA: 0x0003E1EF File Offset: 0x0003C3EF

		// Token: 0x060002EA RID: 746 RVA: 0x0003E1F6 File Offset: 0x0003C3F6

		// Token: 0x17000025 RID: 37
		// (get) Token: 0x060002EB RID: 747 RVA: 0x0003E1FE File Offset: 0x0003C3FE

		// Token: 0x17000026 RID: 38
		// (get) Token: 0x060002EC RID: 748 RVA: 0x0003E205 File Offset: 0x0003C405
		public static bool EditUiSeen
		{
			get
			{
				return P20._editPushed || P20._editSeen;
			}
		}

		// Token: 0x17000027 RID: 39
		// (get) Token: 0x060002ED RID: 749 RVA: 0x0003E218 File Offset: 0x0003C418


		// Token: 0x060002EF RID: 751 RVA: 0x0003E263 File Offset: 0x0003C463

		// Token: 0x060002F1 RID: 753 RVA: 0x0003E280 File Offset: 0x0003C480
		private static bool TryConfigArm(byte[] data, int slot, int decryptSlot)
		{
			bool flag;
			try
			{
				if (P20.PushLocked)
				{
					GameBridge.Log("push_locked=1");
					flag = false;
				}
				else if (FurnitureSync.Rebuilding)
				{
					GameBridge.Log("apply_guard_skip=1 rebuild_guard_skip=1");
					flag = false;
				}
				else if (!P20.ArmPrecheck(slot))
				{
					flag = false;
				}
				else if (!P20.SceneGuardArm())
				{
					flag = false;
				}
				else
				{
					string text = null;
					string text2 = null;
					string text3 = null;
					if (data != null && data.Length != 0 && data[0] == 123)
					{
						text = new UTF8Encoding(false).GetString(data);
						text2 = "plain";
					}
					else
					{
						int num = ((decryptSlot >= 0) ? decryptSlot : slot);
						byte[] array;
						string text4;
						if (SaveStore.TryDecrypt(data, num, out array, out text4) && array != null)
						{
							text = new UTF8Encoding(false).GetString(array);
							text2 = "decrypt:" + num.ToString();
						}
						else
						{
							int num2 = 0;
							while (num2 < 1000 && text == null)
							{
								if (SaveStore.TryDecrypt(data, num2, out array, out text4) && array != null)
								{
									text = new UTF8Encoding(false).GetString(array);
									text2 = "decrypt:" + num2.ToString();
								}
								num2++;
							}
						}
						if (text == null)
						{
							text3 = "plain_null";
						}
					}
					object obj = null;
					if (text != null)
					{
						string text4;
						object obj2 = GameBridge.DeserializeSave(text, out text4);
						if (obj2 == null)
						{
							text3 = "json";
						}
						else
						{
							object obj3 = GameBridge.Prop(obj2, "UserRoomDataWrapper");
							if (obj3 == null)
							{
								text3 = "wrapper";
							}
							else
							{
								obj = GameBridge.Prop(obj3, "UserRoomData");
								if (obj == null)
								{
									text3 = "urd";
								}
							}
						}
					}
					if (obj == null)
					{
						GameBridge.Log("friend_urd=fail reason=" + (text3 ?? "unknown") + ((text3 == "plain_null") ? (" len=" + ((data == null) ? 0 : data.Length).ToString()) : ""));
						flag = false;
					}
					else
					{
						int num3 = -1;
						try
						{
							num3 = EnterRoom.PrepareHostUrd(obj);
						}
						catch
						{
						}
						// d280: an empty host room (0 placements) is valid; PrepareHostUrd returns 0. Only negative = failure.
						if (num3 < 0)
						{
							GameBridge.Log("friend_urd=fail reason=place_" + num3.ToString());
							flag = false;
						}
						else
						{
							P20.KeepGuestAvatar(obj);
							EnterRoom.SetHostUrd(obj);
							FurnitureSync.HostUrd = obj;
							try
							{
								FurnitureSync.PurgeClones();
							}
							catch
							{
							}
							try
							{
								int num4 = FurnitureSync.CountList(GameBridge.Prop(obj, "UserRoomItemPlacementDataList"));
								GameBridge.Log("hosturd set=ok n=" + num4.ToString() + " src=p20");
								GameBridge.Log("hosturd n=" + num4.ToString());
								try
								{
									Type type = GameBridge.T("RoomItemObjectHandler");
									int num5 = -1;
									if (type != null)
									{
										Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
										num5 = ((il2CppReferenceArray == null) ? 0 : il2CppReferenceArray.Length);
									}
									int num6 = 527;
									int num7 = num5 - num6;
									GameBridge.Log(string.Concat(new string[]
									{
										"handlers=",
										num5.ToString(),
										" expect=",
										num6.ToString(),
										" diff=",
										num7.ToString()
									}));
									if (num7 > 0)
									{
										try
										{
											EnterOverlay.ShowToast("场景有残留，建议重启");
										}
										catch
										{
										}
									}
								}
								catch
								{
								}
							}
							catch
							{
							}
							try { P20.CaptureOrigSelect(); } catch { }
							ConfigHook.Suspended = false;
							ConfigHook.HookOk = false;
							ConfigHook.LastConfig = null;
							GameBridge.Log("friend_urd_src=" + (text2 ?? "-"));
							GameBridge.Log("friend_urd=ok type=" + GameBridge.ClassName(obj) + " place=" + num3.ToString());
							GameBridge.Log("graffiti_suspend=1");
							GameBridge.Log("config_inject=1 rewrite=0");
							GameBridge.Log("config_arm=1");
							GuestSession.Begin("config_arm");
							try
							{
								SessionDirty.Mark();
							}
							catch
							{
							}
							P20.ResetEntryState("config_arm");
							P20._armed = true;
							P20._injectLive = false;
							try
							{
								GameBridge.Log("inject_live=0 why=auto");
							}
							catch
							{
							}
							P20._armFromMemory = false;
							int num8 = -1;
							int num9 = -1;
							try
							{
								string text4;
								P20.ResolveGuestSlot(out num8, out num9, out text4);
							}
							catch
							{
							}
							if (num8 <= 0)
							{
								num8 = -1;
								GameBridge.Log("slot_unknown=1 reason=no_slot");
							}
							if (num9 <= 0)
							{
								try
								{
									num9 = SlotInjector.RoomIdOfSlot(num8);
								}
								catch
								{
								}
							}
							if (num9 <= 0)
							{
								GameBridge.Log("slot_unknown=1 reason=no_room");
								num9 = num8;
							}
							P20._armSlot = num8;
							P20._armRoomId = num9;
							P20._expectItems = num3;
							P20._expectHandlers = num3 + 4;
							P20._okStableN = 0;
							P20._okStableAt = DateTime.MinValue;
							P20._selEnterDone = false;
							P20._enterStartAt = DateTime.MinValue;
							P20._enterConfirmAt = DateTime.MinValue;
							P20._enterTries = 0;
							P20._enterWaitLogAt = DateTime.MinValue;
							P20._abortWhy = null;
							P20._lateN = 0;
							P20._eaStartLogged = false;
							P20._eaGateLogged = false;
							P20._eaPushAt = DateTime.MinValue;
							P20._eaStageAt = DateTime.MinValue;
							P20._eaStage = 0;
							P20._eaRelaxLogged = false;
							P20._eaDrainLogged = false;
							P20._autoListAt = DateTime.MinValue;
							P20._entered = false;
							EnterOverlay.ShowFull("正在通过官方换房进入房主的房间…");
							flag = true;
						}
					}
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("friend_urd=fail reason=ex_" + ex.GetType().Name);
				flag = false;
			}
			if (!flag)
			{
			    try { ConfigHook.Suspended = false; } catch { }
			    GameBridge.Log("cfg_sus_reset=1 reason=arm_false");
			}
			return flag;
		}

		// Token: 0x060002F2 RID: 754 RVA: 0x0003E878 File Offset: 0x0003CA78
		public static void ArmFile(string path, string key)
		{
			try
			{
				if (P20.SceneGuardArm())
				{
					if (EnterRoom.ConfigInject)
					{
						if (!GameBridge.IsActiveScene("S_HomeScene"))
						{
							bool flag = false;
							bool flag2 = false;
							try
							{
								flag = GameBridge.IsActiveScene("S_RoomScene");
								flag2 = GameBridge.IsEditSceneLoaded();
							}
							catch
							{
							}
							if (flag && !flag2)
							{
								byte[] array = null;
								try
								{
									array = File.ReadAllBytes(path);
								}
								catch
								{
								}
								if (array != null && array.Length != 0)
								{
									P20._pendingArmData = array;
									P20._pendingSlot = -1;
									P20._pendingRoomId = -1;
									P20._pendingSrcHint = key;
									P20._pendingDecryptSlot = -1;
									P20._pendingKey = key;
									P20._pendingIsFile = true;
									P20._pendingHas = true;
									GameBridge.Log("v2_pending_arm=1 slot=-1 roomid=-1 via=file");
									P20.BeginV2("arm_file");
								}
								return;
							}
							GameBridge.Log("p20_arm skip reason=not_home scene=" + GameBridge.ActiveSceneName());
						}
						else
						{
							byte[] array2 = null;
							try
							{
								array2 = File.ReadAllBytes(path);
							}
							catch
							{
							}
							if (array2 != null && array2.Length != 0)
							{
								int num = -1;
								try
								{
									int num2;
									string text;
									num = (P20.ResolveGuestSlot(out num, out num2, out text) ? num : (-1));
								}
								catch
								{
								}
								if (P20.TryConfigArm(array2, num, -1))
								{
									return;
								}
							}
						}
					}
					byte[] array3 = File.ReadAllBytes(path);
					for (int i = 0; i <= 999; i++)
					{
						string text;
						byte[] array4;
						if (SaveStore.TryDecrypt(array3, i, out array4, out text))
						{
							P20.Arm(new UTF8Encoding(false).GetString(array4), key);
							return;
						}
					}
					GameBridge.Log("p20_arm key=" + (key ?? "-") + " fail reason=decrypt file=" + path);
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("p20_arm key=" + (key ?? "-") + " fail err=" + ex.GetType().Name);
			}
		}

		// Token: 0x060002F3 RID: 755 RVA: 0x0003EA90 File Offset: 0x0003CC90
		private static string ZeroKey(string json, string key, List<string> cleaned)
		{
			string text2;
			try
			{
				string text = "\"" + key + "\"\\s*:\\s*-?\\d+";
				if (!Regex.Match(json, text).Success)
				{
					text2 = json;
				}
				else
				{
					if (cleaned != null && !cleaned.Contains(key))
					{
						cleaned.Add(key);
					}
					text2 = Regex.Replace(json, text, "\"" + key + "\":0", 0, TimeSpan.FromSeconds(2.0));
				}
			}
			catch
			{
				text2 = json;
			}
			return text2;
		}

		// Token: 0x060002F4 RID: 756 RVA: 0x0003EB14 File Offset: 0x0003CD14
		private static string SanitizeSubAvatars(string json, out int oldN)
		{
			oldN = 0;
			if (string.IsNullOrEmpty(json))
			{
				return json;
			}
			int length = json.Length;
			List<string> list = new List<string>();
			int num = json.IndexOf("\"RoomSubAvatarDataList\"", 4);
			if (num >= 0)
			{
				int num2 = json.IndexOf(':', num + "\"RoomSubAvatarDataList\"".Length);
				int num3 = ((num2 < 0) ? (-1) : json.IndexOf('[', num2));
				int num4 = -1;
				if (num3 >= 0)
				{
					int num5 = 0;
					bool flag = false;
					bool flag2 = false;
					for (int i = num3; i < json.Length; i++)
					{
						char c = json[i];
						if (flag)
						{
							if (flag2)
							{
								flag2 = false;
							}
							else if (c == '\\')
							{
								flag2 = true;
							}
							else if (c == '"')
							{
								flag = false;
							}
						}
						else if (c == '"')
						{
							flag = true;
						}
						else if (c == '[')
						{
							num5++;
						}
						else if (c == ']')
						{
							num5--;
							if (num5 == 0)
							{
								num4 = i;
								break;
							}
						}
					}
				}
				if (num4 > num3)
				{
					string text = json.Substring(num3, num4 - num3 + 1);
					int num6 = 0;
					int num7 = 0;
					while ((num7 = text.IndexOf("SubAvatarId", num7, 4)) >= 0)
					{
						num6++;
						num7 += 11;
					}
					oldN = num6;
					json = json.Substring(0, num3) + "[]" + json.Substring(num4 + 1);
					list.Add("RoomSubAvatarDataList");
				}
			}
			string text2 = json;
			text2 = P20.ZeroKey(text2, "BgmId", list);
			text2 = P20.ZeroKey(text2, "AlbumId", list);
			text2 = P20.ZeroKey(text2, "RoomAvatarPoseId", list);
			try
			{
				int num8 = text2.IndexOf("\"RoomAvatarData\"", 4);
				if (num8 >= 0)
				{
					int num9 = text2.IndexOf('{', num8);
					if (num9 >= 0)
					{
						int num10 = 0;
						int num11 = -1;
						for (int j = num9; j < text2.Length; j++)
						{
							if (text2[j] == '{')
							{
								num10++;
							}
							else if (text2[j] == '}')
							{
								num10--;
								if (num10 == 0)
								{
									num11 = j;
									break;
								}
							}
						}
						if (num11 > num9)
						{
							MatchCollection matchCollection = Regex.Matches(text2.Substring(num9, num11 - num9 + 1), "\"([A-Za-z0-9_]*List[A-Za-z0-9_]*)\"\\s*:\\s*\\[");
							for (int k = matchCollection.Count - 1; k >= 0; k--)
							{
								int num12 = num9 + matchCollection[k].Index + matchCollection[k].Length - 1;
								int num13 = 0;
								int num14 = -1;
								for (int l = num12; l < text2.Length; l++)
								{
									if (text2[l] == '[')
									{
										num13++;
									}
									else if (text2[l] == ']')
									{
										num13--;
										if (num13 == 0)
										{
											num14 = l;
											break;
										}
									}
								}
								if (num14 >= num12)
								{
									string value = matchCollection[k].Groups[1].Value;
									if (num14 == num12 + 1)
									{
										if (!list.Contains(value))
										{
											list.Add(value);
										}
									}
									else
									{
										if (!list.Contains(value))
										{
											list.Add(value);
										}
										text2 = text2.Substring(0, num12) + "[]" + text2.Substring(num14 + 1);
									}
								}
							}
						}
					}
				}
			}
			catch
			{
			}
			GameBridge.Log(string.Concat(new string[]
			{
				"sanitize subavatars=",
				oldN.ToString(),
				" len=",
				length.ToString(),
				"->",
				text2.Length.ToString()
			}));
			GameBridge.Log("sanitize fields=" + string.Join(",", list.ToArray()));
			return text2;
		}

		// Token: 0x060002F5 RID: 757 RVA: 0x0003EEB8 File Offset: 0x0003D0B8
		public static void Arm(string json, string source)
		{
			try
			{
				if (!GameBridge.IsActiveScene("S_HomeScene"))
				{
					GameBridge.Log("p20_arm skip reason=not_home scene=" + GameBridge.ActiveSceneName());
				}
				else
				{
					P20._armSlot = -1;
					P20._armRoomId = -1;
					P20._armNoSelect = false;
					P20._armFromMemory = false;
					P20._origFields = null;
					P20._panelClosed = false;
					P20._moveNoop = false;
					P20._idsLogged = false;
					P20._stallSince = DateTime.MinValue;
					P20._stallHandlers = -1;
					P20._stallLoadSince = DateTime.MinValue;
					P20._stallShown = false;
					P20._stallCount = 0;
					P20._browseOnly = false;
					P20._stallKind = null;
					P20._directMissing = false;
					P20._roomSeenAt = DateTime.MinValue;
					P20._slowBannerShown = false;
					P20._placedChangeAt = DateTime.MinValue;
					P20._handlersChangeAt = DateTime.MinValue;
					P20._leaving = false;
					P20._leaveBlack = false;
					P20._leaveUnloaded = false;
					P20._leavePendingCheck = false;
					P20._leaveNoop = 0;
					P20._leaveResetSent = false;
					P20._leaveTries = 0;
					P20._loadIgnoreSince = DateTime.MinValue;
					P20._loadIgnored = false;
					P20._lastReady = false;
					try
					{
						SelectGuardPatch.Ensure();
					}
					catch
					{
					}
					/* RepoSavePatch removed */
					if (P20._armed)
					{
						P20.Restore("re-arm");
					}
					P20._shaBefore = P20.ContentSha24();
					try
					{
						string text = ArmedSlotPath();
						if (text != null && File.Exists(text))
						{
						}
					}
					catch
					{
					}
					GameBridge.Log("p20_arm key=" + (source ?? "-") + " armed=0 slot_sha=" + P20._shaBefore);
					string text2 = Regex.Replace(Regex.Replace(json, "\"UserRoomId\"\\s*:\\s*\\{\\s*\"Index\"\\s*:\\s*-?\\d+", "\"UserRoomId\":{\"Index\":" + P20._armSlot.ToString(), 0, TimeSpan.FromSeconds(2.0)), "\"LocalFileSlot\"\\s*:\\s*\\{\\s*\"SlotId\"\\s*:\\s*-?\\d+", "\"LocalFileSlot\":{\"SlotId\":" + P20._armSlot.ToString(), 0, TimeSpan.FromSeconds(2.0));
					int num = 0;
					string text3;
					object obj = GameBridge.DeserializeSave(P20.SanitizeSubAvatars(text2, out num), out text3);
					if (obj == null)
					{
						GameBridge.Log("sanitize fail err=" + (text3 ?? "-"));
						GameBridge.Log("p20_prepare=fail reason=deserialize err=" + text3);
					}
					else
					{
						P20._lastUrd = GameBridge.UserRoomDataOf(obj);
						int num3;
						int num2 = GameBridge.SaveRoomId(obj, out num3);
						if (num2 != P20._armRoomId || num3 != P20._armSlot)
						{
							GameBridge.Log("p20_prepare=fail reason=id room=" + num2.ToString() + " slot=" + num3.ToString());
						}
						else
						{
							GameBridge.Log("temp_disabled=1");
							if (P20.PreinjectBackup(P20._armSlot))
							{
								P20.CaptureOrigCur();
								string text4;
								if (!P20.SwapRepo(obj, out text4))
								{
									GameBridge.Log("p20_replace=fail " + text4);
								}
								else
								{
									P20._armed = true;
									P20._injectLive = true;
									P20._repoRestored = false;
									P20._urdRestored = false;
									P20._urdPending = false;
									P20._urdExpect = P20._oldCount;
									P20._urdReloadPushed = false;
									P20._urdTries = 0;
									P20._urdHold = false;
									P20._urdTryAt = DateTime.MinValue;
									P20._urdNoTargetLogged = false;
									P20._loadedLogged = false;
									P20._maxPlaced = 0;
									P20._nextProgressAt = DateTime.MinValue;
									P20._expectItems = GameBridge.SaveItemCount(obj);
									P20._expectHandlers = ((P20._expectItems >= 0) ? (P20._expectItems + 4) : (-1));
									P20._okStableN = 0;
									P20._okStableAt = DateTime.MinValue;
									P20._selEnterDone = false;
									P20._enterStartAt = DateTime.MinValue;
									P20._enterConfirmAt = DateTime.MinValue;
									P20._enterTries = 0;
									P20._enterWaitLogAt = DateTime.MinValue;
									P20._abortWhy = null;
									P20._lateN = 0;
									P20._eaStartLogged = false;
									P20._eaGateLogged = false;
									P20._eaPushAt = DateTime.MinValue;
									P20._eaStageAt = DateTime.MinValue;
									P20._eaStage = 0;
									P20._eaRelaxLogged = false;
									P20._eaDrainLogged = false;
									P20._editPushed = false;
									P20._uiForceHidden = false;
									P20._uiProbeAt = DateTime.MinValue;
									P20._uiProbeN = 0;
									P20._entered = false;
									P20._exitDone = false;
									P20._roomSeen = false;
									P20._editSeen = false;
									P20._roomStableAt = DateTime.MinValue;
									P20._armedAt = DateTime.UtcNow;
									P20._watchdogFired = false;
									P20._editGoneFrames = 0;
									P20._dlgPrev = false;
									P20._guestName = P20.SaveName(obj);
									GameBridge.Log(string.Concat(new string[]
									{
										"p20_arm key=",
										source ?? "-",
										" armed=1 room=",
										P20._armRoomId.ToString(),
										" slot=",
										P20._armSlot.ToString()
									}));
									object obj2 = GameBridge.Prop(obj, "UserRoomDataWrapper");
									bool flag = false;
									string text5 = null;
									if (obj2 != null)
									{
										try
										{
											object obj3;
											flag = GameBridge.CachePut(P20._armSlot, obj2, out obj3, out text5);
											P20._origWrapper = obj3;
										}
										catch (Exception ex)
										{
											text5 = ex.GetType().Name;
										}
									}
									GameBridge.Log(string.Concat(new string[]
									{
										"p20_cache=",
										flag ? "ok" : "fail",
										" roomid=",
										P20._armRoomId.ToString(),
										" ",
										text5 ?? "-"
									}));
									string text6;
									bool flag2 = P20.SelectMemory(P20._armSlot, out text6);
									GameBridge.Log(string.Concat(new string[]
									{
										"p20_select=",
										flag2 ? "ok" : "fail",
										" sel=",
										P20._armSlot.ToString(),
										" via=",
										text6 ?? "-"
									}));
									GameBridge.Log(string.Concat(new string[]
									{
										"p20_io slot=",
										P20._armSlot.ToString(),
										" content_sha_before=",
										P20._shaBefore,
										" content_sha_after=",
										P20.ContentSha24(),
										" io=0"
									}));
								}
							}
						}
					}
				}
			}
			catch (Exception ex2)
			{
				GameBridge.Log("p20_arm=fail err=" + ex2.GetType().Name + ": " + ex2.Message);
			}
		}

		// Token: 0x060002F6 RID: 758 RVA: 0x0003F6C4 File Offset: 0x0003D8C4
		private static void UiProbeTick()
		{
			try
			{
				if (P20._uiProbeN < 16 && !(P20._uiProbeAt == DateTime.MinValue))
				{
					DateTime utcNow = DateTime.UtcNow;
					if (!(utcNow < P20._uiProbeAt))
					{
						P20._uiProbeAt = utcNow.AddSeconds(0.5);
						GameBridge.LogUiProbe(P20._uiProbeN);
						P20._uiProbeN++;
						if (P20._uiProbeN >= 16)
						{
							P20._uiProbeAt = DateTime.MinValue;
						}
					}
				}
			}
			catch
			{
			}
		}


		// Token: 0x060002F9 RID: 761 RVA: 0x00040668 File Offset: 0x0003E868
		private static void ClearPendingArm(string why)
		{
			if (!P20._pendingHas)
			{
				return;
			}
			P20._pendingHas = false;
			P20._pendingArmData = null;
			P20._pendingKey = null;
			P20._pendingIsFile = false;
			GameBridge.Log("v2_pending_arm=0 reason=" + (why ?? "-"));
		}

		// Token: 0x060002FA RID: 762 RVA: 0x000406A3 File Offset: 0x0003E8A3
		private static void DrainExtraScenes()
		{
			GameBridge.Log("drain_disabled=1 where=drain");
		}

		// Token: 0x060002FB RID: 763 RVA: 0x000406B0 File Offset: 0x0003E8B0
		private static bool SceneGuardArm()
		{
			try
			{
				int num = GameBridge.CountLoadedRooms();
				if (num > 1)
				{
					GameBridge.Log("scene_guard hold>1 n=" + num.ToString());
					try
					{
						EnterOverlay.ShowBanner("场景异常，请重启游戏");
					}
					catch
					{
					}
					P20.AbortEnter("scene_guard");
					return false;
				}
			}
			catch
			{
			}
			return true;
		}

		// Token: 0x060002FC RID: 764 RVA: 0x00040720 File Offset: 0x0003E920
		private static void KeepGuestAvatar(object hostUrd)
		{
			try
			{
				int num = ((P20._armSlot >= 0) ? P20._armSlot : (-1));
				object obj;
				string text;
				int num2;
				string text2;
				if (!GameBridge.ExpLoadSlotSave(num, out obj, out text, out num2, out text2))
				{
					GameBridge.Log("friend_avatar_keep avatar=0 miss=file err=" + (text2 ?? "-"));
				}
				else
				{
					object obj2 = GameBridge.Prop(obj, "UserRoomDataWrapper");
					object obj3 = ((obj2 == null) ? null : GameBridge.Prop(obj2, "UserRoomData"));
					if (obj3 == null)
					{
						GameBridge.Log("friend_avatar_keep avatar=0 miss=urd");
					}
					else
					{
						List<string> list = new List<string>();
						int num3 = 0;
						int num4 = 0;
						int num5 = 0;
						int num6 = 0;
						int num7 = 0;
						try
						{
							object obj4 = GameBridge.Prop(obj3, "RoomAvatarData");
							if (obj4 != null && GameBridge.SetProp(hostUrd, "RoomAvatarData", obj4))
							{
								num3 = 1;
							}
							else
							{
								list.Add("avatar");
							}
						}
						catch
						{
							list.Add("avatar");
						}
						try
						{
							object obj5 = GameBridge.Prop(obj3, "MainAvatarSlotId");
							if (obj5 != null && GameBridge.SetProp(hostUrd, "MainAvatarSlotId", obj5))
							{
								num4 = 1;
							}
							else
							{
								list.Add("mainSlot");
							}
						}
						catch
						{
							list.Add("mainSlot");
						}
						try
						{
							object obj6 = GameBridge.Prop(obj3, "RoomAvatarData");
							object obj7 = ((obj6 == null) ? null : GameBridge.Prop(obj6, "RoomAvatarPoseId"));
							if (obj7 != null && obj6 != null && GameBridge.SetProp(obj6, "RoomAvatarPoseId", obj7))
							{
								num5 = 1;
							}
							else if (obj7 != null)
							{
								num5 = 1;
							}
							else
							{
								list.Add("pose");
							}
						}
						catch
						{
							list.Add("pose");
						}
						try
						{
							object obj8 = GameBridge.Prop(obj3, "RoomSubAvatarDataList");
							if (obj8 != null && GameBridge.SetProp(hostUrd, "RoomSubAvatarDataList", obj8))
							{
								num6 = 1;
							}
							else
							{
								list.Add("sub");
							}
						}
						catch
						{
							list.Add("sub");
						}
						try
						{
							object obj9 = GameBridge.Prop(obj3, "RoomCameraData");
							if (obj9 != null && GameBridge.SetProp(hostUrd, "RoomCameraData", obj9))
							{
								num7 = 1;
							}
							else
							{
								list.Add("cam");
							}
						}
						catch
						{
							list.Add("cam");
						}
						GameBridge.Log(string.Concat(new string[]
						{
							"friend_avatar_keep avatar=",
							num3.ToString(),
							" mainSlot=",
							num4.ToString(),
							" pose=",
							num5.ToString(),
							" sub=",
							num6.ToString(),
							" cam=",
							num7.ToString(),
							" src=",
							num.ToString(),
							(list.Count == 0) ? "" : (" miss=" + string.Join(",", list.ToArray()))
						}));
					}
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("friend_avatar_keep avatar=0 miss=ex_" + ex.GetType().Name);
			}
		}

		// Token: 0x060002FD RID: 765 RVA: 0x00040A90 File Offset: 0x0003EC90
		private static void ResumePendingArm()
		{
			try
			{
				if (P20._pendingHas)
				{
					bool flag = false;
					try
					{
						flag = GameBridge.IsActiveScene("S_HomeScene");
					}
					catch
					{
					}
					if (flag)
					{
						int pendingSlot = P20._pendingSlot;
						if (P20._pendingIsFile)
						{
							string pendingKey = P20._pendingKey;
							P20.ClearPendingArm("resume_file");
							P20.ArmFile((P20._pendingKey == null) ? pendingKey : P20._pendingKey, pendingKey);
							GameBridge.Log("v2_resume_arm ok=1 slot=-1 via=file");
						}
						else
						{
							byte[] pendingArmData = P20._pendingArmData;
							int pendingRoomId = P20._pendingRoomId;
							string pendingSrcHint = P20._pendingSrcHint;
							int pendingDecryptSlot = P20._pendingDecryptSlot;
							P20.ClearPendingArm("resume");
							bool flag2 = false;
							try
							{
								flag2 = P20.ArmBytes(pendingArmData, pendingSlot, pendingRoomId, pendingSrcHint, pendingDecryptSlot);
							}
							catch
							{
							}
							if (flag2)
							{
								GameBridge.Log("v2_resume_arm ok=1 slot=" + pendingSlot.ToString());
							}
							else
							{
								GameBridge.Log("v2_resume_arm ok=0 slot=" + pendingSlot.ToString() + " err=arm_fail");
								P20.AbortEnter("resume_arm");
							}
						}
					}
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("v2_resume_arm ok=0 err=" + ex.GetType().Name);
				P20.AbortEnter("resume_arm");
			}
		}

		// Token: 0x060002FE RID: 766 RVA: 0x00040BD8 File Offset: 0x0003EDD8
		private static void BeginV2(string why)
		{
			try
			{
				P20._flow = P20.Flow.None;
				if (P20._injectLive)
				{
					try
					{
						P20.Restore("v2");
					}
					catch
					{
					}
				}
				P20._urdPending = false;
				P20._urdRestored = false;
				P20._reloadUntil = DateTime.MinValue;
				GameBridge.Log("v2_lock_release=1 pending_after=0");
				try
				{
					GameBridge.TryReadCurrentSelectUserRoomId(out P20._savedSelect);
				}
				catch
				{
					P20._savedSelect = -1;
				}
				int num = 0;
				string text = null;
				string text2 = null;
				try
				{
					num = GameBridge.UnloadRoomSceneHandlers(out text, out text2);
				}
				catch (Exception ex)
				{
					text2 = ex.GetType().Name;
				}
				if (num > 0)
				{
					GameBridge.Log(string.Concat(new string[]
					{
						"room_unload_flag ok=1 via=",
						text ?? "-",
						" flags=inject:",
						((P20._injectLive) ? 1 : 0).ToString(),
						" temp:",
						((P20._tempMode) ? 1 : 0).ToString(),
						" err=",
						text2 ?? "-"
					}));
					P20._v2Active = true;
					P20._v2Started = DateTime.UtcNow;
					P20._v2Until = DateTime.UtcNow.AddSeconds(5.0);
					P20._v2StopAt = DateTime.UtcNow.AddSeconds(0.6);
					P20._v2Unloaded = false;
					GameBridge.Log("v2_begin why=" + (why ?? "-") + " select=" + P20._savedSelect.ToString());
				}
				else
				{
					GameBridge.Log("room_unload_flag ok=0 err=" + (text2 ?? "no_handler"));
					GameBridge.Log("v2_skip reason=no_handler");
					P20._v2Active = false;
					P20._unloadTried = false;
					P20._unloadFallback = false;
					P20._flow = P20.Flow.HomeArm;
					P20._flowDeadline = DateTime.UtcNow.AddSeconds(10.0);
					int num2 = ((P20._savedSelect > 0) ? P20._savedSelect : (-1));
					bool flag = false;
					try
					{
						string text3;
						flag = GameBridge.SetSelectUserRoomIdDirect(num2, out text3);
					}
					catch
					{
					}
					GameBridge.Log("select_restore=" + num2.ToString() + " ok=" + ((flag) ? 1 : 0).ToString());
					P20.ResumePendingArm();
				}
			}
			catch (Exception ex2)
			{
				GameBridge.Log("room_unload_flag ok=0 err=" + ex2.GetType().Name);
			}
		}

		// Token: 0x060002FF RID: 767 RVA: 0x00040E9C File Offset: 0x0003F09C
		private static void V2Tick()
		{
			try
			{
				DateTime utcNow = DateTime.UtcNow;
				if (P20._v2Active)
				{
					bool flag = GameBridge.IsSceneLoaded("S_RoomScene");
					if (flag && !P20._v2Unloaded && utcNow >= P20._v2StopAt && P20._v2StopAt != DateTime.MinValue)
					{
						P20._v2Unloaded = true;
						GameBridge.Log("drain_disabled=1 where=v2");
						GameBridge.Log("v2_stop wait=0.6 unload=0 seq=-1 rooms_after=" + GameBridge.CountLoadedRooms().ToString());
					}
					if (!flag)
					{
						P20._v2Active = false;
						GameBridge.Log("scene_gone waited=" + ((int)Math.Max(0.0, (utcNow - P20._v2Started).TotalSeconds)).ToString());
						if (GameBridge.IsActiveScene("S_HomeScene"))
						{
							P20._unloadTried = false;
							P20._unloadFallback = false;
							P20._flow = P20.Flow.HomeArm;
							P20._flowDeadline = DateTime.UtcNow.AddSeconds(10.0);
							int num = ((P20._savedSelect > 0) ? P20._savedSelect : (-1));
							bool flag2 = false;
							try
							{
								string text;
								flag2 = GameBridge.SetSelectUserRoomIdDirect(num, out text);
							}
							catch
							{
							}
							GameBridge.Log("select_restore=" + num.ToString() + " ok=" + ((flag2) ? 1 : 0).ToString());
							P20.ResumePendingArm();
						}
					}
					else if (utcNow >= P20._v2Until)
					{
						P20._v2Active = false;
						P20._v3Active = true;
						P20._v3Until = utcNow.AddSeconds(10.0);
						bool flag3 = false;
						try
						{
							string text;
							string text2;
							flag3 = GameBridge.PushMoveToTitleRequest(out text, out text2);
						}
						catch
						{
						}
						if (flag3)
						{
							GameBridge.Log("p26_title push=1 via=v3");
						}
						else
						{
							GameBridge.Log("p26_title push=0 via=v3");
						}
					}
				}
				else if (P20._v3Active)
				{
					bool flag4 = false;
					try
					{
						flag4 = GameBridge.IsActiveScene("S_HomeScene");
					}
					catch
					{
					}
					if (flag4)
					{
						P20._v3Active = false;
						GameBridge.Log("home=1");
						int num2 = ((P20._savedSelect > 0) ? P20._savedSelect : (-1));
						bool flag5 = false;
						try
						{
							string text2;
							flag5 = GameBridge.SetSelectUserRoomIdDirect(num2, out text2);
						}
						catch
						{
						}
						if (flag5)
						{
							GameBridge.Log("select_restore=" + num2.ToString() + " ok=1 sel=" + num2.ToString());
						}
						else
						{
							GameBridge.Log("select_restore=" + num2.ToString() + " ok=0 sel=" + num2.ToString());
						}
						if (!flag5 || num2 <= 0)
						{
							P20.AbortNoSelect(num2);
						}
						else
						{
							P20.ResumePendingArm();
							if (!P20._pendingHas)
							{
								P20.EnterFlow("v3_home");
							}
						}
					}
					else if (utcNow >= P20._v3Until)
					{
						P20._v3Active = false;
						GameBridge.Log("p26_enter fail select=-1");
						P20.ClearPendingArm("v3_fail");
						P20.AbortEnter("v3_fail");
					}
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000300 RID: 768 RVA: 0x000411CC File Offset: 0x0003F3CC
		public static void AbortEnter(string why)
		{
			try
			{
				GameBridge.Log("abort_enter why=" + (why ?? "-"));
				P20._abortWhy = why ?? "-";
				P20._lateN = 0;
				bool flag = false;
				try
				{
					flag = GameBridge.IsActiveScene("S_RoomScene");
				}
				catch
				{
				}
				if (flag)
				{
					try
					{
						P20.Restore("abort");
					}
					catch
					{
					}
				}
				if (!P20._urdRestored && P20._injectLive)
				{
					P20._urdPending = true;
					P20._abortArmed = true;
					P20._abortDeadline = DateTime.UtcNow.AddSeconds(60.0);
				}
				if (!P20._urdRestored || flag)
				{
					GuestSession.Active = true;
					GuestSession.HostMode = false;
					GuestSession.UrDPending = true;
					GameBridge.Log("guest_session=1 urd_pending=1 reason=abort:" + (why ?? "-"));
				}
				else
				{
					GuestSession.Clear(true, "abort:" + (why ?? "-"));
				}
				P20._flow = P20.Flow.None;
				P20._autoListAt = DateTime.MinValue;
				P20.ClearPendingArm("abort:" + (why ?? "-"));
			}
			catch
			{
			}
		}

		// Token: 0x06000301 RID: 769 RVA: 0x00041340 File Offset: 0x0003F540
		private static void AbortTick()
		{
			try
			{
				if (P20._abortArmed)
				{
					if (!(DateTime.UtcNow < P20._abortDeadline))
					{
						P20._abortArmed = false;
						P20.ForceUnlock("abort_timeout");
						GameBridge.Log("save_unlock force=1 reason=abort_timeout");
						P20._injectLive = false;
						try
						{
							GameBridge.Log("inject_live=0 why=auto");
						}
						catch
						{
						}
						P20._urdPending = false;
						GuestSession.Clear(true, "abort_timeout");
					}
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000302 RID: 770 RVA: 0x000413CC File Offset: 0x0003F5CC
		private static bool EnterStable(int rooms, int inst, int placed, int handlers)
		{
			if (rooms != 1 || inst != 1 || P20._expectItems < 0 || placed != P20._expectItems || P20._expectHandlers <= 0 || handlers < P20._expectHandlers)
			{
				P20._okStableN = 0;
				P20._okStableAt = DateTime.MinValue;
				return false;
			}
			DateTime utcNow = DateTime.UtcNow;
			if (P20._okStableAt == DateTime.MinValue || (utcNow - P20._okStableAt).TotalMilliseconds > 1500.0)
			{
				P20._okStableN = 1;
				P20._okStableAt = utcNow;
				return false;
			}
			P20._okStableAt = utcNow;
			P20._okStableN++;
			return P20._okStableN >= 3;
		}

		// Token: 0x06000303 RID: 771 RVA: 0x00041478 File Offset: 0x0003F678
		private static void LateEnterTick()
		{
			try
			{
				if (P20._armed && !P20._entered)
				{
					if (P20._abortWhy != null && P20._abortWhy.IndexOf("enter_timeout", 4) >= 0)
					{
						int num = -1;
						int num2 = -1;
						int num3 = -1;
						int num4 = -1;
						try
						{
							num = GameBridge.CountLoadedRooms();
						}
						catch
						{
						}
						try
						{
							int num5;
							num2 = GameBridge.CountInstallers(out num5);
						}
						catch
						{
						}
						bool flag = num == 1 && num2 == 1 && P20._expectItems >= 0 && P20._expectHandlers > 0;
						if (flag)
						{
							try
							{
								string text;
								num3 = GameBridge.PlacedRoomObjectCount(out text);
							}
							catch
							{
							}
							try
							{
								num4 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
							}
							catch
							{
							}
						}
						if (!flag || num3 != P20._expectItems || num4 < P20._expectHandlers)
						{
							P20._lateN = 0;
						}
						else
						{
							P20._lateN++;
							if (P20._lateN >= 3)
							{
								P20._lateN = 0;
								P20._entered = true;
								GuestSession.SetStable("late");
								P20._abortArmed = false;
								P20._abortDeadline = DateTime.MinValue;
								GuestSession.Active = true;
								GuestSession.HostMode = false;
								GuestSession.UrDPending = true;
								GameBridge.Log(string.Concat(new string[]
								{
									"p26_enter ok=1 scene=",
									GameBridge.ActiveSceneName(),
									" placed=",
									num3.ToString(),
									" expect=",
									P20._expectItems.ToString(),
									" expect_handlers=",
									P20._expectHandlers.ToString(),
									" rooms=1 inst=1 tries=",
									P20._enterTries.ToString(),
									" (late=1)"
								}));
								P20.DrainExtraScenes();
								P20.EnsureSelectAfterEnter();
							}
						}
					}
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000304 RID: 772 RVA: 0x00041698 File Offset: 0x0003F898
		private static bool EnsureSelectAfterEnter()
		{
			if (P20._selEnterDone)
			{
				int num = -1;
				try
				{
					GameBridge.TryReadCurrentSelectUserRoomId(out num);
				}
				catch
				{
				}
				return num > 0;
			}
			int num2 = -1;
			try
			{
				GameBridge.TryReadCurrentSelectUserRoomId(out num2);
			}
			catch
			{
			}
			if (num2 > 0)
			{
				P20._selEnterDone = true;
				return true;
			}
			P20._selEnterDone = true;
			bool flag = false;
			try
			{
				string text;
				flag = GameBridge.SetSelectUserRoomIdDirect((P20._armSlot >= 0) ? P20._armSlot : (-1), out text);
			}
			catch
			{
			}
			int num3 = -1;
			try
			{
				GameBridge.TryReadCurrentSelectUserRoomId(out num3);
			}
			catch
			{
			}
			GameBridge.Log(string.Concat(new string[]
			{
				"select_restore=",
				((P20._armSlot >= 0) ? P20._armSlot : (-1)).ToString(),
				" ok=",
				((flag) ? 1 : 0).ToString(),
				" verify=",
				num3.ToString()
			}));
			if (num3 > 0)
			{
				return true;
			}
			GameBridge.Log("select_restore fail=1 verify=" + num3.ToString());
			try
			{
				P20.AbortEnter("select_restore_fail");
			}
			catch
			{
			}
			return false;
		}

		// Token: 0x06000305 RID: 773 RVA: 0x000417DC File Offset: 0x0003F9DC
		private static int IrPlaced()
		{
			int num;
			try
			{
				string text;
				num = GameBridge.PlacedRoomObjectCount(out text);
			}
			catch
			{
				num = -1;
			}
			return num;
		}

		// Token: 0x06000306 RID: 774 RVA: 0x0004180C File Offset: 0x0003FA0C
		private static int IrExpect()
		{
			if (P20._expectItems > 0)
			{
				return P20._expectItems;
			}
			int num;
			try
			{
				object hostUrd = FurnitureSync.HostUrd;
				num = FurnitureSync.CountList((hostUrd == null) ? null : GameBridge.Prop(hostUrd, "UserRoomItemPlacementDataList"));
			}
			catch
			{
				num = -1;
			}
			return num;
		}

		// Token: 0x06000307 RID: 775 RVA: 0x00041860 File Offset: 0x0003FA60
		private static string IrName()
		{
			int irStage = P20._irStage;
			switch (irStage)
			{
			case 1:
				return "to_home";
			case 2:
				return "home_wait";
			case 3:
				return "select";
			case 4:
				return "enter";
			case 5:
				return "wait";
			default:
				if (irStage == 31)
				{
					return "home_ready";
				}
				switch (irStage)
				{
				case 50:
					return "nav";
				case 51:
					return "list";
				case 52:
					return "confirm";
				case 53:
					return "wait";
				default:
					return "idle";
				}
			}
		}

		// Token: 0x06000308 RID: 776 RVA: 0x000418F0 File Offset: 0x0003FAF0
		private static void DialogProbeTick()
		{
			bool flag = false;
			try
			{
				flag = GameBridge.ActiveSceneName() == "S_DialogScene";
			}
			catch
			{
			}
			if (!flag)
			{
				P20._dlgSeen = false;
				return;
			}
			if (P20._dlgSeen)
			{
				return;
			}
			P20._dlgSeen = true;
			List<string> list = new List<string>();
			try
			{
				string[] array = new string[] { "Text", "TMP_Text" };
				for (int i = 0; i < array.Length; i++)
				{
					Type type = GameBridge.T(array[i]);
					if (!(type == null))
					{
						Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
						int num = 0;
						while (il2CppReferenceArray != null && num < il2CppReferenceArray.Length)
						{
							UnityEngine.Object @object = null;
							try
							{
								@object = il2CppReferenceArray[num];
							}
							catch
							{
								goto IL_0112;
							}
							goto IL_0097;
							IL_0112:
							num++;
							continue;
							IL_0097:
							if (@object == null)
							{
								goto IL_0112;
							}
							Component component = @object as Component;
							GameObject gameObject = ((component == null) ? null : component.gameObject);
							if (gameObject == null || gameObject.scene.name != "S_DialogScene")
							{
								goto IL_0112;
							}
							string text = null;
							try
							{
								text = GameBridge.Prop(@object, "text") as string;
							}
							catch
							{
							}
							if (!string.IsNullOrEmpty(text))
							{
								list.Add(text);
								goto IL_0112;
							}
							goto IL_0112;
						}
					}
				}
			}
			catch
			{
			}
			string text2 = ((list.Count > 0) ? list[0] : "none");
			string text3 = ((list.Count > 1) ? list[1] : "none");
			GameBridge.Log(string.Concat(new string[] { "edit_dialog seen=1 scene=S_DialogScene text1=\"", text2, "\" text2=\"", text3, "\"" }));
		}

		// Token: 0x06000309 RID: 777 RVA: 0x00041B04 File Offset: 0x0003FD04
		private static bool ArmPendingNow(out string err)
		{
			err = null;
			if (!P20._pendingHas || P20._pendingArmData == null)
			{
				GameBridge.Log("pending_materialize ok=0 err=no_pending");
				err = "no_pending";
				return false;
			}
			bool flag;
			try
			{
				int num = ((P20._pendingDecryptSlot >= 0) ? P20._pendingDecryptSlot : P20._pendingSlot);
				string text = null;
				try
				{
					byte[] array;
					string text2;
					if (SaveStore.TryDecrypt(P20._pendingArmData, num, out array, out text2) && array != null)
					{
						text = new UTF8Encoding(false).GetString(array);
					}
				}
				catch
				{
				}
				if (text == null)
				{
					try
					{
						text = new UTF8Encoding(false).GetString(P20._pendingArmData);
					}
					catch
					{
					}
				}
				if (text == null)
				{
					GameBridge.Log("pending_materialize ok=0 err=decode");
					err = "decode";
					flag = false;
				}
				else
				{
					object obj = null;
					try
					{
						string text2;
						obj = GameBridge.DeserializeSave(text, out text2);
					}
					catch
					{
					}
					object obj2 = ((obj == null) ? null : GameBridge.UserRoomDataOf(obj));
					if (obj2 == null)
					{
						GameBridge.Log("pending_materialize ok=0 err=deser");
						err = "deser";
						flag = false;
					}
					else
					{
						try
						{
							EnterRoom.SetHostUrd(obj2);
						}
						catch
						{
						}
						try
						{
							FurnitureSync.HostUrd = obj2;
						}
						catch
						{
						}
						try
						{
							ConfigHook.Suspended = false;
						}
						catch
						{
						}
						P20._armSlot = P20._pendingSlot;
						P20._armRoomId = P20._pendingRoomId;
						P20.ResetEntryState("pending_arm");
						P20._armed = true;
						try { P20.CaptureOrigSelect(); } catch { }
						GameBridge.Log(string.Concat(new string[]
						{
							"arm_ctx slot=",
							P20._armSlot.ToString(),
							" room=",
							P20._armRoomId.ToString(),
							" armed=1"
						}));
						try
						{
							P20.PreinjectBackup(P20._armSlot);
						}
						catch
						{
						}
						int num2 = -1;
						try
						{
							num2 = FurnitureSync.CountList(GameBridge.Prop(obj2, "UserRoomItemPlacementDataList"));
						}
						catch
						{
						}
						P20._expectItems = num2;
						P20._expectHandlers = ((num2 >= 0) ? (num2 + 4) : (-1));
						GameBridge.Log("pending_materialize ok=1 n=" + num2.ToString() + " expect=" + num2.ToString());
						GameBridge.Log("hook_src=friend_urd set=1 n=" + num2.ToString());
						flag = true;
					}
				}
			}
			catch (Exception ex)
			{
				err = ex.GetType().Name;
				GameBridge.Log("pending_materialize ok=0 err=" + err);
				flag = false;
			}
			return flag;
		}

		// Token: 0x0600030A RID: 778 RVA: 0x00041DD8 File Offset: 0x0003FFD8
		private static void ClearOverlay()
		{
			try
			{
				GameBridge.Log("overlay_before visible=" + ((EnterOverlay.Visible) ? 1 : 0).ToString() + " keep=" + ((EnterOverlay.Keep) ? 1 : 0).ToString());
			}
			catch
			{
			}
			try
			{
				EnterOverlay.SetKeep(false);
			}
			catch
			{
			}
			try
			{
				EnterOverlay.Hide();
			}
			catch
			{
			}
			try
			{
				GameBridge.Log("overlay_clear keep=0 visible=0");
			}
			catch
			{
			}
		}

		// Token: 0x0600030B RID: 779 RVA: 0x00041E7C File Offset: 0x0004007C
		private static void HideModUi()
		{
			try
			{
				Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(GameBridge.T("GameObject")));
				int num = 0;
				while (il2CppReferenceArray != null && num < il2CppReferenceArray.Length)
				{
					GameObject gameObject = il2CppReferenceArray[num] as GameObject;
					if (!(gameObject == null) && gameObject.name != null && (gameObject.name.IndexOf("RoomPreview", 5) >= 0 || gameObject.name.IndexOf("EnterOverlay", 5) >= 0 || gameObject.name.IndexOf("Badge", 5) >= 0))
					{
						gameObject.SetActive(false);
					}
					num++;
				}
				P20._irUiHidden = true;
				GameBridge.Log("click_hide=1");
			}
			catch
			{
			}
		}

		// Token: 0x0600030C RID: 780 RVA: 0x00041F38 File Offset: 0x00040138
		private static void RestoreModUi()
		{
			if (!P20._irUiHidden)
			{
				return;
			}
			try
			{
				Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(GameBridge.T("GameObject")));
				int num = 0;
				while (il2CppReferenceArray != null && num < il2CppReferenceArray.Length)
				{
					GameObject gameObject = il2CppReferenceArray[num] as GameObject;
					if (!(gameObject == null) && gameObject.name != null && (gameObject.name.IndexOf("RoomPreview", 5) >= 0 || gameObject.name.IndexOf("EnterOverlay", 5) >= 0 || gameObject.name.IndexOf("Badge", 5) >= 0))
					{
						gameObject.SetActive(true);
					}
					num++;
				}
				P20._irUiHidden = false;
				GameBridge.Log("click_restore=1");
			}
			catch
			{
			}
		}

		// Token: 0x0600030D RID: 781 RVA: 0x00042000 File Offset: 0x00040200
		public static void InjectReenter(int slot)
		{
			try
			{
				object hostUrd = FurnitureSync.HostUrd;
				if (hostUrd != null)
				{
					EnterRoom.SetHostUrd(hostUrd);
					ConfigHook.Suspended = false;
					int num = -1;
					try
					{
						num = FurnitureSync.CountList(GameBridge.Prop(hostUrd, "UserRoomItemPlacementDataList"));
					}
					catch
					{
					}
					GameBridge.Log("hook_src=friend_urd set=1 n=" + num.ToString());
				}
			}
			catch
			{
			}
			P20._irSlot = slot;
			P20._irOrigSlot = P20._armSlot;
			P20._irClickRetried = false;
			bool flag = false;
			bool flag2 = false;
			try
			{
				flag = GameBridge.IsActiveScene("S_RoomScene");
				flag2 = GameBridge.IsEditSceneLoaded();
			}
			catch
			{
			}
			P20._irPushAt = DateTime.MinValue;
			if (flag && !flag2)
			{
				int num2 = -1;
				try
				{
					int num3;
					string text;
					P20.ResolveGuestSlot(out num2, out num3, out text);
				}
				catch
				{
				}
				P20._irFromSlot = num2;
				P20._irSlot = num2;
				P20._armSlot = num2;
				P20._armRoomId = num2;
				P20._armed = true;
				P20._irPushN = 0;
				P20._irLoadingSeen = false;
				P20._irUiHidden = false;
				P20._irHomeTried = false;
				P20._irHpTry = 0;
				P20._irHpAt = DateTime.MinValue;
				GameBridge.Log("route=home_push");
				P20._irStage = 90;
				P20._irStart = DateTime.UtcNow;
				P20._irStepAt = DateTime.UtcNow;
				P20._irPushAt = DateTime.MinValue;
				GameBridge.Log("inject_reenter start slot=" + num2.ToString());
				return;
			}
			GameBridge.Log("route=home_fallback");
			P20._irRetried = false;
			P20._irClickRetried = false;
			P20._irHomeAt = DateTime.MinValue;
			P20._irStage = 1;
			P20._irStart = DateTime.UtcNow;
			P20._irStepAt = DateTime.UtcNow;
			GameBridge.Log("inject_reenter start slot=" + slot.ToString());
		}

		// Token: 0x0600030E RID: 782 RVA: 0x000421C4 File Offset: 0x000403C4
		private static void InjectReenterTick()
		{
			if (P20._irStage <= 0)
			{
				return;
			}
			DateTime utcNow = DateTime.UtcNow;
			if (utcNow >= P20._irLogAt)
			{
				P20._irLogAt = utcNow.AddSeconds(1.0);
				GameBridge.Log(string.Concat(new string[]
				{
					"inject_reenter step=",
					P20.IrName(),
					" scene=",
					GameBridge.ActiveSceneName(),
					" placed=",
					P20.IrPlaced().ToString(),
					" expect=",
					P20.IrExpect().ToString()
				}));
			}
			if ((utcNow - P20._irStart).TotalSeconds > 40.0)
			{
				GameBridge.Log("inject_reenter fail reason=timeout");
				P20._irStage = 0;
				return;
			}
			bool flag = false;
			try
			{
				flag = GameBridge.IsActiveScene("S_HomeScene");
			}
			catch
			{
			}
			bool flag2 = false;
			try
			{
				flag2 = GameBridge.IsActiveScene("S_RoomScene");
			}
			catch
			{
			}
			if (P20._irStage == 60)
			{
				bool flag3 = false;
				string text;
				try
				{
					flag3 = FurnitureSync.ReloadRoomViaLoader(out text);
				}
				catch
				{
					text = "ex";
				}
				if (flag3)
				{
					P20._irStage = 61;
					P20._irStepAt = utcNow;
					return;
				}
				if (!P20._irLoaderFallback)
				{
					P20._irLoaderFallback = true;
					GameBridge.Log("route=inroom fallback=loader_fail err=" + (text ?? "-"));
					P20._irStage = 50;
					P20._irStepAt = utcNow;
					P20._irPushAt = DateTime.MinValue;
					return;
				}
				GameBridge.Log("inject_reenter fail reason=loader_fail");
				P20._irStage = 0;
				return;
			}
			else if (P20._irStage == 61)
			{
				if (utcNow >= P20._irLogAt)
				{
					P20._irLogAt = utcNow.AddSeconds(1.0);
					GameBridge.Log("route=loader step=wait placed=" + P20.IrPlaced().ToString() + " expect=" + P20.IrExpect().ToString());
				}
				int num = P20.IrPlaced();
				int num2 = P20.IrExpect();
				if (flag2 && num2 > 0 && num == num2)
				{
					int num3 = -1;
					try
					{
						num3 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
					}
					catch
					{
					}
					GameBridge.Log(string.Concat(new string[]
					{
						"inroom_reload ok=1 placed=",
						num.ToString(),
						" expect=",
						num2.ToString(),
						" handlers=",
						num3.ToString()
					}));
					P20._irStage = 0;
					return;
				}
				if ((utcNow - P20._irStepAt).TotalSeconds >= 15.0)
				{
					GameBridge.Log("inroom_reload ok=0 reason=timeout placed=" + num.ToString());
					if (!P20._irLoaderFallback)
					{
						P20._irLoaderFallback = true;
						GameBridge.Log("route=inroom fallback=loader_timeout");
						P20._irStage = 50;
						P20._irStepAt = utcNow;
						P20._irPushAt = DateTime.MinValue;
						return;
					}
					P20._irStage = 0;
				}
				return;
			}
			else
			{
				if (P20._irStage == 90)
				{
					int num4 = -1;
					try
					{
						num4 = FurnitureSync.CountList(GameBridge.Prop(FurnitureSync.HostUrd, "UserRoomItemPlacementDataList"));
					}
					catch
					{
					}
					int irFromSlot = P20._irFromSlot;
					GameBridge.Log(string.Concat(new string[]
					{
						"reload_set host=",
						num4.ToString(),
						" slot=",
						irFromSlot.ToString(),
						" room=",
						irFromSlot.ToString(),
						" cur=",
						irFromSlot.ToString(),
						" aligned=1"
					}));
					P20._irSlot = irFromSlot;
					P20._armSlot = irFromSlot;
					P20._armRoomId = irFromSlot;
					bool flag4 = false;
					try
					{
						flag4 = GameBridge.IsActiveScene("S_HomeScene");
					}
					catch
					{
					}
					if (!flag4)
					{
						try
						{
							string text2;
							string text3;
							GameBridge.PushMoveToTitleRequest(out text2, out text3);
						}
						catch
						{
						}
					}
					P20._irHpTry = 0;
					P20._irHpAt = DateTime.MinValue;
					P20._irLoadingSeen = false;
					P20.ClearOverlay();
					P20._irStage = 91;
					P20._irStepAt = utcNow;
					return;
				}
				if (P20._irStage == 91)
				{
					bool flag5 = false;
					try
					{
						flag5 = GameBridge.IsActiveScene("S_HomeScene");
					}
					catch
					{
					}
					if (!flag5)
					{
						if ((utcNow - P20._irStepAt).TotalSeconds > 12.0)
						{
							GameBridge.Log("home_push fail reason=home_timeout");
							P20._irStage = 0;
						}
						return;
					}
					string text4 = "-";
					bool flag6 = false;
					try
					{
						flag6 = GameBridge.HasHomePrompt(out text4);
					}
					catch
					{
					}
					if (!flag6 && (utcNow - P20._irStepAt).TotalSeconds < 8.0)
					{
						return;
					}
					GameBridge.Log("home_prompt=1 text=\"" + text4 + "\"");
					bool flag7 = false;
					try
					{
						flag7 = EnterRoom.Busy;
					}
					catch
					{
					}
					if (flag7)
					{
						GameBridge.Log("home_push skip=busy busy=1");
						P20._irHpAt = utcNow;
						return;
					}
					string text5 = "-";
					try
					{
						text5 = GameBridge.ActiveSceneName();
					}
					catch
					{
					}
					bool flag8 = false;
					try
					{
						flag8 = GameBridge.IsActiveScene("S_RoomScene");
					}
					catch
					{
					}
					bool flag9 = false;
					try
					{
						flag9 = GameBridge.IsActiveScene("S_SelectRoomSlotScene");
					}
					catch
					{
					}
					if (text5 != "S_HomeScene" || flag8 || flag9)
					{
						GameBridge.Log("home_push hold reason=scene scene=" + text5 + " slot_scene=" + ((flag9) ? 1 : 0).ToString());
						return;
					}
					GameBridge.Log(string.Concat(new string[]
					{
						"home_push pre scene=",
						text5,
						" slot_scene=",
						((flag9) ? 1 : 0).ToString(),
						" ok=1"
					}));
					P20.ClearOverlay();
					bool flag10 = false;
					try
					{
						string text2;
						string text3;
						flag10 = GameBridge.PushMoveToRoomRequest(out text3, out text2);
					}
					catch
					{
					}
					P20._irHpTry = 1;
					GameBridge.Log("home_push try=1 ok=" + ((flag10) ? 1 : 0).ToString());
					P20._irHpAt = utcNow;
					P20._irStage = 92;
					P20._irStepAt = utcNow;
					return;
				}
				else if (P20._irStage == 92)
				{
					bool flag11 = false;
					try
					{
						flag11 = GameBridge.IsActiveScene("S_HomeScene");
					}
					catch
					{
					}
					bool flag12 = false;
					try
					{
						flag12 = GameBridge.IsActiveScene("S_RoomScene");
					}
					catch
					{
					}
					if (!P20._irLoadingSeen)
					{
						bool flag13 = false;
						try
						{
							flag13 = GameBridge.LoadingSeen();
						}
						catch
						{
						}
						if (flag13)
						{
							P20._irLoadingSeen = true;
							P20._irLoadingAt = utcNow;
							GameBridge.Log("loading_seen=1");
							bool flag14 = false;
							try
							{
								flag14 = EnterOverlay.Visible;
							}
							catch
							{
							}
							string text6 = "-";
							int num5 = 0;
							try
							{
								GameBridge.UiTopProbe(out text6, out num5);
							}
							catch
							{
							}
							if (flag14 || num5 == 1)
							{
								P20.ClearOverlay();
								GameBridge.Log("overlay_clear_during_load=1");
							}
						}
					}
					if (utcNow >= P20._irLogAt)
					{
						P20._irLogAt = utcNow.AddSeconds(1.0);
						bool flag15 = false;
						try
						{
							flag15 = EnterOverlay.Visible;
						}
						catch
						{
						}
						bool flag16 = false;
						try
						{
							flag16 = EnterRoom.Busy;
						}
						catch
						{
						}
						string text7 = "-";
						int num6 = 0;
						try
						{
							GameBridge.UiTopProbe(out text7, out num6);
						}
						catch
						{
						}
						if (num6 == 1)
						{
							P20.HideModUi();
							GameBridge.UiTopProbe(out text7, out num6);
							if (num6 == 1)
							{
								GameBridge.Log("ui_block=self go=" + text7);
							}
						}
						GameBridge.Log(string.Concat(new string[]
						{
							"home_wait t=",
							((int)(utcNow - P20._irHpAt).TotalSeconds).ToString(),
							" loading=",
							((P20._irLoadingSeen) ? 1 : 0).ToString(),
							" scene=",
							GameBridge.ActiveSceneName(),
							" overlay=",
							((flag15) ? 1 : 0).ToString(),
							" busy=",
							((flag16) ? 1 : 0).ToString(),
							" ui_top=",
							text7
						}));
					}
					if (!P20._irLoadingSeen)
					{
						if (!flag11)
						{
							bool flag17 = false;
							try
							{
								flag17 = GameBridge.ActiveSceneName() == "S_DialogScene";
							}
							catch
							{
							}
							GameBridge.Log("home_push abort reason=left_home scene=" + GameBridge.ActiveSceneName() + " dialog=" + ((flag17) ? 1 : 0).ToString());
							P20.RestoreModUi();
							P20._irStage = 0;
							return;
						}
						if (flag11 && (utcNow - P20._irHpAt).TotalSeconds >= 8.0 && P20._irHpTry < 2)
						{
							P20._irHpTry = 2;
							P20.HideModUi();
							string text8 = "-";
							int num7 = -1;
							string text9 = "-";
							bool flag18 = false;
							try
							{
								flag18 = GameBridge.HomeClickByPrompt(out text8, out num7, out text9);
							}
							catch
							{
							}
							GameBridge.Log("home_click_prompt=1 ok=" + ((flag18) ? 1 : 0).ToString());
							if (!flag18)
							{
								GameBridge.Log("home_click_prompt ok=0 reason=no_handler go=" + text8);
							}
							P20._irClickAt = utcNow;
							P20._irHpAt = utcNow;
							return;
						}
						if (P20._irHpTry >= 2 && P20._irClickAt != DateTime.MinValue && (utcNow - P20._irClickAt).TotalSeconds >= 6.0)
						{
							GameBridge.Log("home_click_prompt ok=0 reason=no_loading");
							P20.RestoreModUi();
							P20._irStage = 0;
							return;
						}
						if ((utcNow - P20._irStepAt).TotalSeconds > 40.0)
						{
							GameBridge.Log("home_push fail reason=no_loading");
							P20._irStage = 0;
						}
						return;
					}
					else
					{
						int num8 = P20.IrPlaced();
						int num9 = P20.IrExpect();
						if (flag12 && num9 >= 0 && num8 == num9)
						{
							int num10 = -1;
							try
							{
								num10 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
							}
							catch
							{
							}
							GameBridge.Log(string.Concat(new string[]
							{
								"home_push ok=1 placed=",
								num8.ToString(),
								" expect=",
								num9.ToString(),
								" handlers=",
								num10.ToString()
							}));
							P20.RestoreModUi();
							P20.TriggerEditAuto("home_push");
							P20._irStage = 0;
							return;
						}
						if ((utcNow - P20._irLoadingAt).TotalSeconds >= 5.0 && num8 < 0)
						{
							bool flag19 = false;
							try
							{
								flag19 = GameBridge.ActiveSceneName() == "S_DialogScene";
							}
							catch
							{
							}
							if (flag11 || flag19)
							{
								GameBridge.Log("home_push abort reason=load_cancelled dialog=" + ((flag19) ? 1 : 0).ToString());
								P20.RestoreModUi();
								P20._irStage = 0;
								return;
							}
						}
						if ((utcNow - P20._irLoadingAt).TotalSeconds > 25.0)
						{
							GameBridge.Log("home_push fail reason=scene_timeout placed=" + num8.ToString());
							P20.RestoreModUi();
							P20._irStage = 0;
						}
						return;
					}
				}
				else if (P20._irStage == 80)
				{
					if (utcNow >= P20._irLogAt)
					{
						P20._irLogAt = utcNow.AddSeconds(1.0);
						GameBridge.Log("auto_list t=" + ((int)(utcNow - P20._irStart).TotalSeconds).ToString() + " step=open");
					}
					P20.HideModUi();
					try
					{
						string text10;
						P20.ArmPendingNow(out text10);
					}
					catch
					{
					}
					try
					{
						EnterRoom.SetHostUrd(FurnitureSync.HostUrd);
					}
					catch
					{
					}
					try
					{
						ConfigHook.Suspended = false;
					}
					catch
					{
					}
					int num11 = -1;
					try
					{
						num11 = FurnitureSync.CountList(GameBridge.Prop(FurnitureSync.HostUrd, "UserRoomItemPlacementDataList"));
					}
					catch
					{
					}
					GameBridge.Log("slotsui_set host=" + num11.ToString() + " slot=" + P20._irSlot.ToString());
					string text11 = "-";
					string text12 = "-";
					bool flag20 = false;
					try
					{
						flag20 = GameBridge.PushSlotOpenX(out text11, out text12);
					}
					catch
					{
					}
					GameBridge.Log("slotsui_open ok=" + ((flag20) ? 1 : 0).ToString() + " via=" + text11);
					if (!flag20)
					{
						string text13 = "-";
						string text14 = "-";
						bool flag21 = false;
						try
						{
							flag21 = GameBridge.TrySlotLoaderX(out text13, out text14);
						}
						catch
						{
						}
						GameBridge.Log("slotsui_fail reason=open loader_direct=" + ((flag21) ? 1 : 0).ToString());
						P20._irStage = 83;
						P20._irStepAt = utcNow;
						return;
					}
					P20._irStage = 81;
					P20._irStepAt = utcNow;
					return;
				}
				else if (P20._irStage == 81)
				{
					if (utcNow >= P20._irLogAt)
					{
						P20._irLogAt = utcNow.AddSeconds(1.0);
						GameBridge.Log("auto_list t=" + ((int)(utcNow - P20._irStart).TotalSeconds).ToString() + " step=card");
					}
					bool flag22 = false;
					try
					{
						flag22 = GameBridge.IsActiveScene("S_SelectRoomSlotScene");
					}
					catch
					{
					}
					if (flag22 && (utcNow - P20._irStepAt).TotalSeconds >= 0.5)
					{
						P20._irStage = 82;
						P20._irStepAt = utcNow;
						return;
					}
					if ((utcNow - P20._irStart).TotalSeconds > 5.0)
					{
						string text15 = "-";
						string text16 = "-";
						bool flag23 = false;
						try
						{
							flag23 = GameBridge.TrySlotLoaderX(out text15, out text16);
						}
						catch
						{
						}
						GameBridge.Log("slotsui_fail reason=open loader_direct=" + ((flag23) ? 1 : 0).ToString());
						P20._irStage = 83;
						P20._irStepAt = utcNow;
					}
					return;
				}
				else if (P20._irStage == 82)
				{
					if (utcNow >= P20._irLogAt)
					{
						P20._irLogAt = utcNow.AddSeconds(1.0);
						GameBridge.Log("auto_list t=" + ((int)(utcNow - P20._irStart).TotalSeconds).ToString() + " step=card");
					}
					string text17 = "-";
					string text18 = "-";
					string text19 = "-";
					bool slotPickOk = false;
					try
					{
						slotPickOk = GameBridge.PickSlotCellX(P20._irSlot, out text17, out text18, out text19);
					}
					catch
					{
					}
					if (slotPickOk)
					{
						GameBridge.Log(string.Concat(new string[]
						{
							"slotsui_click slot=",
							P20._irSlot.ToString(),
							" name=",
							text18,
							" path=",
							text19,
							" via=",
							text17
						}));
						P20._irStage = 83;
						P20._irStepAt = utcNow;
						return;
					}
					string text20 = "-";
					string text21 = "-";
					bool flag25 = false;
					try
					{
						flag25 = GameBridge.TrySlotLoaderX(out text20, out text21);
					}
					catch
					{
					}
					GameBridge.Log("slotsui_fail reason=card_missing loader_direct=" + ((flag25) ? 1 : 0).ToString());
					P20._irStage = 83;
					P20._irStepAt = utcNow;
					return;
				}
				else if (P20._irStage == 83)
				{
					if (utcNow >= P20._irLogAt)
					{
						P20._irLogAt = utcNow.AddSeconds(1.0);
						GameBridge.Log("auto_list t=" + ((int)(utcNow - P20._irStart).TotalSeconds).ToString() + " step=enter");
					}
					bool flag26 = false;
					try
					{
						flag26 = GameBridge.IsActiveScene("S_RoomScene");
					}
					catch
					{
					}
					int num12 = -1;
					try
					{
						num12 = GameBridge.CurrentRoomIdFromUrd();
					}
					catch
					{
					}
					int num13 = P20.IrPlaced();
					int num14 = P20.IrExpect();
					if (flag26 && (num12 == P20._irSlot || num12 < 0) && num14 > 0 && num13 == num14)
					{
						int num15 = -1;
						try
						{
							num15 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
						}
						catch
						{
						}
						GameBridge.Log(string.Concat(new string[]
						{
							"slotsui_enter ok=1 slot=",
							P20._irSlot.ToString(),
							" placed=",
							num13.ToString(),
							" expect=",
							num14.ToString(),
							" handlers=",
							num15.ToString()
						}));
						P20.RestoreModUi();
						P20._irStage = 0;
						return;
					}
					if ((utcNow - P20._irStepAt).TotalSeconds > 15.0)
					{
						GameBridge.Log("slotsui_fail reason=scene_timeout placed=" + num13.ToString());
						P20.RestoreModUi();
						if (!P20._irHomeTried)
						{
							P20._irHomeTried = true;
							GameBridge.Log("fallback=reload_home from=auto_list");
							P20._irStage = 70;
							P20._irStart = DateTime.UtcNow;
							P20._irStepAt = DateTime.UtcNow;
							P20._irPushAt = DateTime.MinValue;
							return;
						}
						GameBridge.Log("inject_fail reason=auto_list");
						P20._irStage = 0;
					}
					return;
				}
				else if (P20._irStage == 70)
				{
					bool flag27 = false;
					try
					{
						flag27 = GameBridge.IsActiveScene("S_HomeScene");
					}
					catch
					{
					}
					if (!flag27)
					{
						if (P20._irPushAt == DateTime.MinValue)
						{
							try
							{
								string text2;
								string text3;
								GameBridge.PushMoveToTitleRequest(out text2, out text3);
							}
							catch
							{
							}
							P20._irPushAt = utcNow;
						}
						if ((utcNow - P20._irStepAt).TotalSeconds > 12.0)
						{
							GameBridge.Log("inject_fail reason=home_click sub=home_timeout");
							GameBridge.Log("reload_fail reason=home_timeout home_wait=" + (utcNow - P20._irStepAt).TotalSeconds.ToString("0.0"));
							P20._irStage = 0;
						}
						return;
					}
					if (P20._irPushAt == DateTime.MinValue || (utcNow - P20._irPushAt).TotalSeconds >= 0.5)
					{
						P20._irPushAt = utcNow;
						bool flag28 = false;
						try
						{
							flag28 = GameBridge.IsActiveScene("S_RoomScene");
						}
						catch
						{
						}
						string text22 = "-";
						bool flag29 = false;
						try
						{
							flag29 = GameBridge.HasHomePrompt(out text22);
						}
						catch
						{
						}
						bool flag30 = false;
						try
						{
							flag30 = GameBridge.LoadingSeen();
						}
						catch
						{
						}
						if (!flag28 && flag29 && !flag30)
						{
							if (P20._irHomeAt == DateTime.MinValue)
							{
								P20._irHomeAt = utcNow;
							}
							double totalSeconds = (utcNow - P20._irHomeAt).TotalSeconds;
							if (totalSeconds >= 1.5)
							{
								GameBridge.Log("reload_guard ok=1 stable=" + totalSeconds.ToString("0.0") + " room_loaded=0 loading=0");
								P20._irStage = 71;
								P20._irStepAt = utcNow;
							}
						}
						else
						{
							P20._irHomeAt = DateTime.MinValue;
						}
					}
					if ((utcNow - P20._irStepAt).TotalSeconds > 12.0)
					{
						GameBridge.Log("inject_fail reason=home_click sub=home_not_stable");
						GameBridge.Log("reload_fail reason=home_not_stable home_wait=" + (utcNow - P20._irStepAt).TotalSeconds.ToString("0.0"));
						P20._irStage = 0;
					}
					return;
				}
				else if (P20._irStage == 71)
				{
					if ((utcNow - P20._irStepAt).TotalSeconds < 0.5)
					{
						return;
					}
					P20._irStage = 72;
					P20._irStepAt = utcNow;
					return;
				}
				else
				{
					if (P20._irStage == 72)
					{
						try
						{
							string text23;
							P20.ArmPendingNow(out text23);
						}
						catch
						{
						}
						try
						{
							EnterRoom.SetHostUrd(FurnitureSync.HostUrd);
						}
						catch
						{
						}
						try
						{
							ConfigHook.Suspended = false;
						}
						catch
						{
						}
						int num16 = -1;
						try
						{
							num16 = FurnitureSync.CountList(GameBridge.Prop(FurnitureSync.HostUrd, "UserRoomItemPlacementDataList"));
						}
						catch
						{
						}
						P20._armSlot = P20._irSlot;
						P20._armRoomId = P20._irSlot;
						GameBridge.Log("reload_set host=" + num16.ToString() + " slot=" + P20._irSlot.ToString());
						P20._irStage = 73;
						P20._irStepAt = utcNow;
						return;
					}
					if (P20._irStage == 73)
					{
						if (!P20._irLoaderTried)
						{
							P20._irLoaderTried = true;
							bool flag31 = false;
							try
							{
								string text24;
								flag31 = FurnitureSync.ReloadRoomViaLoader(out text24);
							}
							catch
							{
							}
							GameBridge.Log("reload_loader ok=" + ((flag31) ? 1 : 0).ToString() + " chan=" + ((flag31) ? 1 : 0).ToString());
							if (flag31)
							{
								P20._irStage = 74;
								P20._irStepAt = utcNow;
								return;
							}
						}
						if (P20._irPushN < 2 && (utcNow - P20._irPushAt).TotalSeconds >= 0.5)
						{
							P20._irPushAt = utcNow;
							P20._irPushN++;
							try
							{
								string text3;
								GameBridge.SetSelectUserRoomIdDirect(P20._irSlot, out text3);
							}
							catch
							{
							}
							try
							{
								string text2;
								string text3;
								GameBridge.PushMoveToRoomRequest(out text3, out text2);
							}
							catch
							{
							}
							GameBridge.Log("reload_push try=" + P20._irPushN.ToString() + " ok=1");
							return;
						}
						if (P20._irClickN < 3 && (utcNow - P20._irPushAt).TotalSeconds >= 1.0)
						{
							P20._irPushAt = utcNow;
							P20._irClickN++;
							if (!P20._irUiHidden)
							{
								P20.HideModUi();
							}
							string text25 = "-";
							int num17 = -1;
							int num18 = 0;
							bool flag32 = false;
							try
							{
								string text26;
								flag32 = GameBridge.SimulateHomeClickGraphic(out text25, out text26, out num18);
							}
							catch
							{
							}
							if (!flag32)
							{
								try
								{
									flag32 = GameBridge.SimulateHomeClickEx(out text25, out num17, out num18);
								}
								catch
								{
								}
							}
							GameBridge.Log("reload_click=" + ((flag32) ? 1 : 0).ToString() + (flag32 ? (" go=" + text25) : ""));
							return;
						}
						if (P20._irClickN >= 3)
						{
							P20._irStage = 74;
							P20._irStepAt = utcNow;
						}
						return;
					}
					else if (P20._irStage == 74)
					{
						if (!P20._irLoadingSeen)
						{
							bool flag33 = false;
							try
							{
								flag33 = GameBridge.LoadingSeen();
							}
							catch
							{
							}
							if (flag33)
							{
								P20._irLoadingSeen = true;
								GameBridge.Log("loading_seen=1");
								P20._irStepAt = utcNow;
							}
							else if ((utcNow - P20._irStepAt).TotalSeconds > 20.0)
							{
								GameBridge.Log("inject_fail reason=home_click sub=no_loading");
								GameBridge.Log("reload_fail reason=no_loading");
								P20.RestoreModUi();
								P20._irStage = 0;
								return;
							}
						}
						int num19 = P20.IrPlaced();
						int num20 = P20.IrExpect();
						if (flag2 && num20 > 0 && num19 == num20)
						{
							int num21 = -1;
							try
							{
								num21 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
							}
							catch
							{
							}
							GameBridge.Log(string.Concat(new string[]
							{
								"reload_ok placed=",
								num19.ToString(),
								" expect=",
								num20.ToString(),
								" handlers=",
								num21.ToString()
							}));
							P20.RestoreModUi();
							P20._irStage = 0;
							return;
						}
						if (P20._irLoadingSeen && (utcNow - P20._irStepAt).TotalSeconds > 20.0)
						{
							bool flag34 = false;
							try
							{
								flag34 = GameBridge.ActiveSceneName() == "S_DialogScene";
							}
							catch
							{
							}
							GameBridge.Log(string.Concat(new string[]
							{
								"reload_stuck scene=",
								GameBridge.ActiveSceneName(),
								" dialog=",
								((flag34) ? 1 : 0).ToString(),
								" placed=",
								num19.ToString()
							}));
						}
						if ((utcNow - P20._irStepAt).TotalSeconds > 20.0)
						{
							GameBridge.Log("inject_fail reason=home_click sub=scene_timeout");
							GameBridge.Log("reload_fail reason=scene_timeout placed=" + num19.ToString() + " loading_seen=" + ((P20._irLoadingSeen) ? 1 : 0).ToString());
							P20.RestoreModUi();
							P20._irStage = 0;
						}
						return;
					}
					else if (P20._irStage == 1)
					{
						GameBridge.Log("inject_reenter step=to_home");
						if (!flag)
						{
							try
							{
								string text2;
								string text3;
								GameBridge.PushMoveToTitleRequest(out text2, out text3);
							}
							catch
							{
							}
							P20._irStage = 2;
							P20._irStepAt = utcNow;
							return;
						}
						P20._irStage = 3;
						P20._irStepAt = utcNow;
						return;
					}
					else if (P20._irStage == 2)
					{
						if (flag)
						{
							P20._irStage = 3;
							P20._irStepAt = utcNow;
							return;
						}
						if ((utcNow - P20._irStepAt).TotalSeconds > 12.0)
						{
							GameBridge.Log("inject_reenter fail reason=home_timeout");
							P20._irStage = 0;
						}
						return;
					}
					else if (P20._irStage == 3)
					{
						bool flag35 = false;
						try
						{
							string text3;
							flag35 = GameBridge.SetSelectUserRoomIdDirect(P20._irSlot, out text3);
						}
						catch
						{
						}
						GameBridge.Log("inject_reenter step=select ok=" + ((flag35) ? 1 : 0).ToString());
						if (!flag35)
						{
							GameBridge.Log("inject_reenter fail reason=no_select");
							P20._irStage = 0;
							return;
						}
						string text27;
						if (!P20.ArmPendingNow(out text27))
						{
							GameBridge.Log("inject_reenter fail reason=materialize_fail err=" + (text27 ?? "-"));
							P20._irStage = 0;
							return;
						}
						P20._irStage = 31;
						P20._irStepAt = utcNow;
						P20._irHomeAt = DateTime.MinValue;
						return;
					}
					else
					{
						if (P20._irStage == 31)
						{
							bool flag36 = false;
							try
							{
								flag36 = P20.EnterGateNow();
							}
							catch
							{
							}
							string text28 = "none";
							try
							{
								string text29;
								float num22;
								P20.FindFader(out text29, out text28, out num22);
							}
							catch
							{
							}
							int num23 = 0;
							try
							{
								num23 = GameBridge.ActiveButtonCount();
							}
							catch
							{
							}
							if (flag && flag36 && num23 >= 3)
							{
								if (P20._irHomeAt == DateTime.MinValue)
								{
									P20._irHomeAt = utcNow;
								}
								double totalSeconds2 = (utcNow - P20._irHomeAt).TotalSeconds;
								if (totalSeconds2 >= 1.0)
								{
									GameBridge.Log(string.Concat(new string[]
									{
										"home_ready ok=1 dwell=",
										totalSeconds2.ToString("0.00"),
										" fader=",
										text28,
										" btns=",
										num23.ToString()
									}));
									GameBridge.Log("inject_reenter step=enter");
									P20._irStage = 4;
									P20._irPushAt = DateTime.MinValue;
									return;
								}
							}
							else
							{
								P20._irHomeAt = DateTime.MinValue;
							}
							if ((utcNow - P20._irStepAt).TotalSeconds >= 8.0)
							{
								string text30 = ((!flag) ? "scene" : ((!flag36) ? "fader" : "btns"));
								GameBridge.Log("home_ready force=1 btns=" + num23.ToString() + " reason=" + text30);
								if (!flag)
								{
									GameBridge.Log("inject_reenter fail reason=home_stuck");
									P20._irStage = 0;
									return;
								}
								if (num23 < 3)
								{
									GameBridge.Log("inject_reenter fail reason=home_ui_not_ready");
									P20._irStage = 0;
									return;
								}
								GameBridge.Log("inject_reenter step=enter");
								P20._irStage = 4;
								P20._irPushAt = DateTime.MinValue;
							}
							return;
						}
						if (P20._irStage == 4)
						{
							if (flag2)
							{
								P20._irStage = 5;
								P20._irStepAt = utcNow;
								return;
							}
							if (P20._irPushAt != DateTime.MinValue && (utcNow - P20._irPushAt).TotalMilliseconds < 500.0)
							{
								return;
							}
							P20._irPushAt = utcNow;
							string text31 = GameBridge.ActiveSceneName();
							if (text31 == "S_HomeScene")
							{
								GameBridge.Log("route scene=S_HomeScene step=nav");
								string text32 = "-";
								bool flag37 = false;
								try
								{
									flag37 = GameBridge.HomeClickNavRooms(out text32);
								}
								catch
								{
								}
								GameBridge.Log("home_nav=rooms ok=" + ((flag37) ? 1 : 0).ToString() + (flag37 ? (" text=\"" + text32 + "\"") : ""));
								if (!flag37 && (utcNow - P20._irStepAt).TotalSeconds >= 12.0)
								{
									try
									{
										GameBridge.HomeButtonScan();
									}
									catch
									{
									}
									GameBridge.Log("inject_reenter fail reason=home_ui_not_ready waited=12.0");
									P20._irStage = 0;
								}
								return;
							}
							if (!(text31 == "S_SelectRoomSlotScene"))
							{
								GameBridge.Log("route scene=" + text31 + " step=confirm");
								string text33 = "-";
								bool flag38 = false;
								try
								{
									flag38 = GameBridge.ListConfirm(out text33);
								}
								catch
								{
								}
								if (flag38)
								{
									GameBridge.Log("list_confirm ok=1 text=\"" + text33 + "\"");
								}
								if ((utcNow - P20._irStepAt).TotalSeconds >= 12.0)
								{
									GameBridge.Log("enter_route=push_fallback");
									try
									{
										string text2;
										string text3;
										GameBridge.PushMoveToRoomRequest(out text3, out text2);
									}
									catch
									{
									}
									P20._irStepAt = utcNow;
								}
								return;
							}
							GameBridge.Log("route scene=S_SelectRoomSlotScene step=card");
							int cardIndex = -1;
							string text34 = "-";
							string text35 = "-";
							bool flag39 = false;
							try
							{
								flag39 = GameBridge.ListClickCard(P20._irSlot, out cardIndex, out text34, out text35);
							}
							catch
							{
							}
							if (flag39)
							{
								GameBridge.Log(string.Concat(new string[]
								{
									"list_click i=",
									cardIndex.ToString(),
									" by=",
									text35,
									" text=\"",
									text34,
									"\" ok=1"
								}));
								P20._irStage = 41;
								P20._irStepAt = utcNow;
								return;
							}
							if ((utcNow - P20._irStepAt).TotalSeconds >= 12.0)
							{
								try
								{
									GameBridge.ListScanDump();
								}
								catch
								{
								}
								GameBridge.Log("inject_reenter fail reason=list_ui_not_ready waited=12.0");
								P20._irStage = 0;
							}
							return;
						}
						else if (P20._irStage == 41)
						{
							if (flag2)
							{
								P20._irStage = 5;
								P20._irStepAt = utcNow;
								return;
							}
							string text36 = GameBridge.ActiveSceneName();
							if (text36 != "S_SelectRoomSlotScene" && text36 != "S_HomeScene")
							{
								string text37 = "-";
								bool flag40 = false;
								try
								{
									flag40 = GameBridge.ListConfirm(out text37);
								}
								catch
								{
								}
								if (flag40)
								{
									GameBridge.Log("list_confirm ok=1 text=\"" + text37 + "\"");
								}
							}
							if ((utcNow - P20._irStepAt).TotalSeconds >= 10.0)
							{
								GameBridge.Log("list_enter ok=0 reason=no_scene");
								if (!P20._irClickRetried)
								{
									P20._irClickRetried = true;
									GameBridge.Log("list_retry=1");
									P20._irStage = 4;
									P20._irStepAt = utcNow;
									P20._irPushAt = DateTime.MinValue;
									return;
								}
								GameBridge.Log("enter_route=push_fallback");
								try
								{
									string text2;
									string text3;
									GameBridge.PushMoveToRoomRequest(out text2, out text3);
								}
								catch
								{
								}
								P20._irStepAt = utcNow;
							}
							return;
						}
						else
						{
							if (P20._irStage != 5)
							{
								return;
							}
							int num25 = P20.IrPlaced();
							int num26 = P20.IrExpect();
							if (flag2 && num26 > 0 && num25 == num26)
							{
								int num27 = -1;
								try
								{
									num27 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
								}
								catch
								{
								}
								GameBridge.Log("list_enter ok=1 placed=" + num25.ToString() + " expect=" + num26.ToString());
								GameBridge.Log("home_click enter ok=1 placed=" + num25.ToString() + " expect=" + num26.ToString());
								GameBridge.Log(string.Concat(new string[]
								{
									"inject_reenter ok=1 placed=",
									num25.ToString(),
									" handlers=",
									num27.ToString(),
									" expect=",
									num26.ToString()
								}));
								P20._irStage = 0;
								return;
							}
							if ((utcNow - P20._irStepAt).TotalSeconds > 12.0)
							{
								int num28 = P20.IrPlaced();
								GameBridge.Log("config_hook_seen=" + ((ConfigHook.HookOk) ? 1 : 0).ToString());
								if (!flag2)
								{
									if (!P20._irRetried)
									{
										P20._irRetried = true;
										GameBridge.Log("reenter_retry n=1 reason=enter_lost");
										P20._irStage = 1;
										P20._irStart = DateTime.UtcNow;
										P20._irStepAt = DateTime.UtcNow;
										return;
									}
									GameBridge.Log("inject_reenter fail reason=enter_lost");
									try
									{
										string text3;
										GameBridge.SetSelectUserRoomIdDirect(P20._irOrigSlot, out text3);
									}
									catch
									{
									}
									GameBridge.Log("reenter_rollback select=" + P20._irOrigSlot.ToString());
								}
								else if (num28 == 7 || (P20.IrExpect() > 0 && num28 == 7))
								{
									GameBridge.Log("inject_reenter fail reason=not_applied");
								}
								else
								{
									GameBridge.Log("inject_reenter fail reason=enter_lost placed=" + num28.ToString() + " expect=" + P20.IrExpect().ToString());
								}
								P20._irStage = 0;
							}
							return;
						}
					}
				}
			}
		}


		// Token: 0x06000313 RID: 787 RVA: 0x00044BCC File Offset: 0x00042DCC
		public static void TriggerEditAuto(string src)
		{
			try { GameBridge.Log("edit_auto trigger src=" + (src ?? "-") + " role=" + (P3Link.GuestActive ? "guest" : "host")); } catch { }
			if (P20._eaStartedForRoom)
			{
				return;
			}
			P20._eaStartedForRoom = true;
			P20._entered = true;
			try
			{
				if (P20._expectItems >= 0)
				{
					P20._expectHandlers = P20._expectItems + 4;
				}
			}
			catch
			{
			}
			P20._eaSrc = src ?? "-";
			P20._eaStartLogged = false;
			P20._eaOkLogged = false;
			P20._eaFailLogged = false;
			P20._eaStage = 0;
			P20._eaStart = DateTime.MinValue;
			P20._eaDwellAt = DateTime.MinValue;
			P20._eaGoodAt = DateTime.MinValue;
			P20._eaStopped = false;
			P20._eaPushCount = 0;
			GameBridge.Log("edit_auto trigger src=" + P20._eaSrc);
		}

		// Token: 0x06000314 RID: 788 RVA: 0x00044C7C File Offset: 0x00042E7C
		private static void AutoEditTick()
		{
			// d303: auto-edit only while an arm/session is actually live. After an exit (own-room restore, exit
			// timeout, watchdog force-idle) _armed is false; before d303 this loop kept running and re-opened
			// S_RoomEditScene on every cancel (d302 05:27:17..05:27:39: edit_auto try=3/4/5 src=config_hook loop).
			if (!P20._armed || P20._exitDone || P20._irStage > 0) return;
			if (P20._flow == P20.Flow.ExitTitleWait || P20._flow == P20.Flow.ExitTitleNext || P20._flow == P20.Flow.ExitHomeWait || P20._flow == P20.Flow.ExitOwnRoom) return;
			bool eaSession = false;
			try { eaSession = SessionGate.Active; } catch { }
			if (!eaSession) return;
			try
			{
				bool flag = false;
				try
				{
					flag = GameBridge.IsEditSceneLoaded();
				}
				catch
				{
				}
				bool flag2 = false;
				try
				{
					flag2 = GameBridge.ReadIsRoomEditSceneActive().GetValueOrDefault();
				}
				catch
				{
				}
				if (flag || flag2)
				{
					if (!P20._eaOkLogged)
					{
						P20._eaOkLogged = true;
						int num;
						if (flag)
						{
							string text = "edit_ok_src=scene is_active=";
							num = ((flag2) ? 1 : 0);
							GameBridge.Log(text + num.ToString() + " scene_loaded=1");
						}
						else
						{
							string text2 = "edit_ok_src=flag is_active=";
							num = ((flag2) ? 1 : 0);
							GameBridge.Log(text2 + num.ToString() + " scene_loaded=0");
						}
						string[] array = new string[6];
						array[0] = "edit_auto ok=1 try=";
						array[1] = P20._eaTries.ToString();
						array[2] = " pushes=";
						array[3] = P20._eaPushCount.ToString();
						array[4] = " waited=";
						int num2 = 5;
						num = (int)Math.Max(0.0, (DateTime.UtcNow - ((P20._eaStart == DateTime.MinValue) ? DateTime.UtcNow : P20._eaStart)).TotalSeconds);
						array[num2] = num.ToString();
						GameBridge.Log(string.Concat(array));
					}
					ConfigHook.Suspended = true;
					P20._eaStopped = true;
				}
				else
				{
					if (P20._eaOkLogged)
					{
						P20._eaOkLogged = false;
						P20._eaStopped = false;
						P20._eaStartLogged = false;
						P20._eaStage = 0;
						P20._eaStart = DateTime.MinValue;
						P20._eaGoodAt = DateTime.MinValue;
						P20._eaDwellAt = DateTime.MinValue;
						P20._eaStartedForRoom = false;
					}
					if (!P20._eaStopped)
					{
						if (P20._eaStart != DateTime.MinValue && !flag && (DateTime.UtcNow - P20._eaStart).TotalSeconds >= 20.0)
						{
							P20._eaStopped = true;
							GameBridge.Log("edit_auto fail reason=timeout waited=20.0");
						}
						else if (!P20._entered)
						{
							P20._eaGoodAt = DateTime.MinValue;
						}
						else
						{
							int num3 = -1;
							int num4 = -1;
							int num5 = -1;
							try
							{
								num3 = GameBridge.CountLoadedRooms();
							}
							catch
							{
							}
							try
							{
								int num;
								num4 = GameBridge.CountInstallers(out num);
							}
							catch
							{
							}
							try
							{
								string text3;
								num5 = GameBridge.PlacedRoomObjectCount(out text3);
							}
							catch
							{
							}
							int num6 = -1;
							try
							{
								num6 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
							}
							catch
							{
							}
							bool flag3 = false;
							try
							{
								flag3 = GameBridge.IsActiveScene("S_RoomScene");
							}
							catch
							{
							}
							bool flag4 = num3 == 1;
							if (!flag4 && flag3)
							{
								flag4 = true;
								if (!P20._eaRelaxLogged)
								{
									P20._eaRelaxLogged = true;
									GameBridge.Log("edit_auto rooms=" + num3.ToString() + " edit_ok=1");
								}
							}
							if (DateTime.UtcNow >= P20._ewLogAt)
							{
								P20._ewLogAt = DateTime.UtcNow.AddSeconds(1.0);
								bool flag5 = false;
								try
								{
									flag5 = GameBridge.ReadIsRoomEditSceneActive().GetValueOrDefault();
								}
								catch
								{
								}
								string[] array2 = new string[6];
								array2[0] = "edit_wait t=";
								int num7 = 1;
								int num = (int)Math.Max(0.0, (DateTime.UtcNow - ((P20._eaStart == DateTime.MinValue) ? DateTime.UtcNow : P20._eaStart)).TotalSeconds);
								array2[num7] = num.ToString();
								array2[2] = " ready=";
								int num8 = 3;
								num = ((flag4) ? 1 : 0);
								array2[num8] = num.ToString();
								array2[4] = " fader=- is_active=";
								int num9 = 5;
								num = ((flag5) ? 1 : 0);
								array2[num9] = num.ToString();
								GameBridge.Log(string.Concat(array2));
							}
							if (!flag4 || num4 != 1 || P20._expectItems < 0 || num5 != P20._expectItems || P20._expectHandlers <= 0 || num6 < P20._expectHandlers)
							{
								P20._eaGoodAt = DateTime.MinValue;
							}
							else
							{
								DateTime utcNow = DateTime.UtcNow;
								if (P20._eaGoodAt == DateTime.MinValue)
								{
									P20._eaGoodAt = utcNow;
								}
								if ((utcNow - P20._eaGoodAt).TotalSeconds >= 1.5)
								{
									if (!P20._eaGateLogged)
									{
										P20._eaGateLogged = true;
										string[] array3 = new string[8];
										array3[0] = "edit_auto gate=off armFromMemory=0 real=";
										int num10 = 1;
										int num = ((P20._armFromMemory) ? 1 : 0);
										array3[num10] = num.ToString();
										array3[2] = " placed=";
										array3[3] = num5.ToString();
										array3[4] = " expect=";
										array3[5] = P20._expectItems.ToString();
										array3[6] = " handlers=";
										array3[7] = num6.ToString();
										GameBridge.Log(string.Concat(array3));
									}
									ConfigHook.Suspended = true;
									if (!P20._eaFailLogged)
									{
										if (P20._eaStart != DateTime.MinValue && (utcNow - P20._eaStart).TotalSeconds >= 20.0)
										{
											P20._eaFailLogged = true;
											P20._eaStopped = true;
											GameBridge.Log("edit_auto fail reason=timeout tries=" + P20._eaTries.ToString() + " waited=20");
											GameBridge.Log("edit_auto ok=0 fallback=manual");
											GameBridge.Log("edit_fail_soft=1 stage=ceiling");
											try
											{
												EnterOverlay.ShowToast("自动进入编辑失败，可手动点编辑");
											}
											catch
											{
											}
											if (!P20._probeAutoDone)
											{
												P20._probeAutoDone = true;
												GameBridge.Log("probe_auto=1 reason=edit_fail");
												try
												{
													EditForce.Run(false);
												}
												catch
												{
												}
											}
										}
										else
										{
											if (P20._eaStage >= 3)
											{
												if (P20._eaPushAt != DateTime.MinValue && (utcNow - P20._eaPushAt).TotalSeconds < 0.5)
												{
													return;
												}
												P20._eaStage = 0;
											}
											else if (P20._eaStage == 0 && P20._eaPushAt != DateTime.MinValue && (utcNow - P20._eaPushAt).TotalSeconds < 3.0)
											{
												return;
											}
											bool flag6 = false;
											try
											{
												flag6 = P20.EnterGateNow();
											}
											catch
											{
											}
											if (flag6)
											{
												if (P20._eaDwellAt == DateTime.MinValue)
												{
													P20._eaDwellAt = utcNow;
												}
												if ((utcNow - P20._eaDwellAt).TotalSeconds >= 0.5)
												{
													if (!P20._eaReadyLogged)
													{
														P20._eaReadyLogged = true;
														GameBridge.Log("enter_gate ready=1 dwell=0.5 ok=1");
													}
													if (P20._eaStage == 0)
													{
														if (!P20._eaStartLogged)
														{
															P20._eaStartLogged = true;
															GameBridge.Log(string.Concat(new string[]
															{
																"edit_auto start placed=",
																num5.ToString(),
																" expect_handlers=",
																P20._expectHandlers.ToString(),
																" src=",
																P20._eaSrc ?? "-"
															}));
														}
														int num11 = num3;
														if (!P20._eaDrainLogged && num3 > 1)
														{
															P20._eaDrainLogged = true;
															try
															{
																P20.DrainExtraScenes();
															}
															catch
															{
															}
															int num12 = -1;
															try
															{
																num12 = GameBridge.CountLoadedRooms();
															}
															catch
															{
															}
															GameBridge.Log("pre_edit_drain rooms_before=" + num11.ToString() + " rooms_after=" + num12.ToString());
														}
														P20._eaTries++;
														P20._eaPushAt = utcNow;
														if (P20._eaStart == DateTime.MinValue)
														{
															P20._eaStart = utcNow;
														}
														GameBridge.EditButtonScan();
														P20.HideModUi();
														bool flag7 = false;
														try
														{
															flag7 = GameBridge.ReadIsRoomEditSceneActive().GetValueOrDefault();
														}
														catch
														{
														}
														string text4 = "edit_push pre is_active=";
														int num = ((flag7) ? 1 : 0);
														GameBridge.Log(text4 + num.ToString() + " scene=" + GameBridge.ActiveSceneName());
														bool flag8 = false;
														string text5 = "button_pusher";
														string text6 = null;
														try
														{
															flag8 = GameBridge.PushMoveEditViaButtonPusher(out text5, out text6);
														}
														catch
														{
														}
														P20._eaPushCount++;
														string[] array4 = new string[6];
														array4[0] = "edit_push via=button_pusher ok=";
														int num13 = 1;
														num = ((flag8) ? 1 : 0);
														array4[num13] = num.ToString();
														array4[2] = " err=";
														array4[3] = text6 ?? "-";
														array4[4] = " try=";
														array4[5] = P20._eaTries.ToString();
														GameBridge.Log(string.Concat(array4));
														P20._eaStage = 33;
														P20._eaStageAt = utcNow;
													}
													else if (P20._eaStage == 33)
													{
														bool flag9 = false;
														try
														{
															flag9 = GameBridge.IsEditSceneLoaded();
														}
														catch
														{
														}
														if (!flag9)
														{
															if ((utcNow - P20._eaStageAt).TotalSeconds >= 3.0 && P20._eaPushCount < 3)
															{
																P20._eaPushAt = utcNow;
																P20.HideModUi();
																bool flag10 = false;
																string text7 = "button_pusher";
																string text8 = null;
																try
																{
																	flag10 = GameBridge.PushMoveEditViaButtonPusher(out text7, out text8);
																}
																catch
																{
																}
																P20._eaPushCount++;
																string[] array5 = new string[6];
																array5[0] = "edit_push via=button_pusher ok=";
																int num14 = 1;
																int num = ((flag10) ? 1 : 0);
																array5[num14] = num.ToString();
																array5[2] = " err=";
																array5[3] = text8 ?? "-";
																array5[4] = " try=";
																array5[5] = P20._eaTries.ToString();
																GameBridge.Log(string.Concat(array5));
																P20._eaStageAt = utcNow;
															}
															else if (P20._eaPushCount >= 3)
															{
																int num15 = 0;
																string text9 = "-";
																string text10 = "-";
																bool flag11 = false;
																try
																{
																	flag11 = GameBridge.ClickEditUiButton(out text9, out text10, out num15);
																}
																catch
																{
																}
																if (flag11)
																{
																	GameBridge.Log(string.Concat(new string[] { "edit_click text=\"", text9, "\" go=", text10, " ok=1" }));
																}
																else
																{
																	GameBridge.Log("edit_click skip=no_match scan=" + num15.ToString());
																}
																P20._eaPushAt = utcNow;
																P20._eaStageAt = utcNow;
																P20._eaPushCount = 4;
															}
														}
													}
													else if (P20._eaStage == 1)
													{
														if (!(utcNow < P20._eaStageAt))
														{
															P20._eaTries++;
															P20._eaPushAt = utcNow;
															bool flag12 = false;
															string text11 = null;
															try
															{
																string text3;
																flag12 = GameBridge.ClickEditButton(out text11, out text3);
															}
															catch
															{
															}
															string[] array6 = new string[6];
															array6[0] = "edit_push via=click ok=";
															int num16 = 1;
															int num = ((flag12) ? 1 : 0);
															array6[num16] = num.ToString();
															array6[2] = " name=";
															array6[3] = text11 ?? "-";
															array6[4] = " try=";
															array6[5] = P20._eaTries.ToString();
															GameBridge.Log(string.Concat(array6));
															if (!flag12)
															{
																try
																{
																	GameBridge.LogButtonScan();
																}
																catch
																{
																}
															}
															P20._eaStage = 2;
															P20._eaStageAt = utcNow.AddMilliseconds(500.0);
														}
													}
													else if (P20._eaStage == 2)
													{
														if (!(utcNow < P20._eaStageAt))
														{
															P20._eaTries++;
															P20._eaPushAt = utcNow;
															bool flag13 = false;
															try
															{
																string text3;
																string text12;
																flag13 = GameBridge.PushMoveRoomEditMemory(out text3, out text12);
															}
															catch
															{
															}
															bool flag14 = false;
															try
															{
																flag14 = GameBridge.ReadIsRoomEditSceneActive().GetValueOrDefault();
															}
															catch
															{
															}
															if (flag13 && !flag14)
															{
																GameBridge.Log("edit_push via=memory ok=1 but inactive=1 try=" + P20._eaTries.ToString());
																if (P20._eaTries < 3)
																{
																	P20._eaStage = 1;
																	P20._eaStageAt = utcNow.AddMilliseconds(500.0);
																}
																else
																{
																	P20._eaStage = 3;
																	P20._eaStageAt = utcNow;
																}
															}
															else
															{
																string text13 = "edit_push via=memory ok=";
																int num = ((flag13) ? 1 : 0);
																GameBridge.Log(text13 + num.ToString() + " try=" + P20._eaTries.ToString());
																if (!flag13)
																{
																	GameBridge.Log("memory_api=none err=memory_false");
																}
																P20._eaStage = 3;
																P20._eaStageAt = DateTime.MinValue;
															}
														}
													}
												}
											}
										}
									}
								}
							}
						}
					}
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000315 RID: 789 RVA: 0x00045994 File Offset: 0x00043B94
		private static void BeginUnloadV2(string why)
		{
			try
			{
				P20._uv2Active = true;
				P20._uv2Why = why ?? "-";
				P20._uv2Until = DateTime.UtcNow.AddSeconds(5.0);
				P20._uv2LogAt = DateTime.UtcNow;
				string text;
				string text2;
				GameBridge.UnloadRoomSceneHandlers(out text, out text2);
				GameBridge.Log("unload_v2 via=handler loaded=" + ((GameBridge.IsSceneLoaded("S_RoomScene")) ? 1 : 0).ToString() + " waited=0 why=" + P20._uv2Why);
			}
			catch
			{
			}
		}

		// Token: 0x06000316 RID: 790 RVA: 0x00045A28 File Offset: 0x00043C28
		private static void UnloadV2Tick()
		{
			try
			{
				if (P20._uv2Active)
				{
					DateTime utcNow = DateTime.UtcNow;
					bool flag = GameBridge.IsSceneLoaded("S_RoomScene");
					if (utcNow >= P20._uv2LogAt)
					{
						P20._uv2LogAt = utcNow.AddSeconds(1.0);
						GameBridge.Log("unload_v2 via=handler loaded=" + ((flag) ? 1 : 0).ToString() + " waited=" + ((int)Math.Max(0.0, ((P20._uv2Until - utcNow).TotalSeconds < 0.0) ? 5.0 : (5.0 - (P20._uv2Until - utcNow).TotalSeconds))).ToString());
					}
					if (!flag)
					{
						P20._uv2Active = false;
					}
					else if (utcNow >= P20._uv2Until)
					{
						P20._uv2Active = false;
						string text;
						string text2;
						GameBridge.PushMoveToTitleRequest(out text, out text2);
						try
						{
							SlotInjector.WriteSelectFile(EnterRoom.ReturnRoomId, out text2);
						}
						catch
						{
						}
						GameBridge.Log("unload_v3=1 waited=5 return_roomid=" + EnterRoom.ReturnRoomId.ToString());
					}
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000317 RID: 791 RVA: 0x00045B84 File Offset: 0x00043D84

		// Token: 0x06000318 RID: 792 RVA: 0x00045BF0 File Offset: 0x00043DF0
		public static bool ArmBytes(byte[] data, int slot, int roomId, string srcHint, int decryptSlot = -1)
		{
            try { SnapP2P.ResetHelloMismatch(); } catch { }
			// d288: remember the guest's own room (>=0; room 0 is valid) before anything below touches select
			try { P20._origSelect = -1; P20.CaptureOrigSelect(); } catch { }
			bool flag;
			try
			{
				if (!P20.SceneGuardArm())
				{
					flag = false;
				}
				else if (!GameBridge.IsActiveScene("S_HomeScene"))
				{
					bool flag2 = false;
					bool flag3 = false;
					try
					{
						flag2 = GameBridge.IsActiveScene("S_RoomScene");
						flag3 = GameBridge.IsEditSceneLoaded();
					}
					catch
					{
					}
					if (flag2 && !flag3)
					{
						P20._pendingArmData = (byte[])data.Clone();
						P20._pendingSlot = slot;
						P20._pendingRoomId = roomId;
						P20._pendingSrcHint = srcHint;
						P20._pendingDecryptSlot = decryptSlot;
						P20._pendingKey = null;
						P20._pendingIsFile = false;
						P20._pendingHas = true;
						GameBridge.Log("v2_pending_arm=1 slot=" + slot.ToString() + " roomid=" + roomId.ToString());
						string text;
						if (!P20.ArmPendingNow(out text))
						{
							GameBridge.Log("pending_materialize ok=0 err=" + (text ?? "-"));
						}
						P20.InjectReenter(slot);
						flag = true;
					}
					else
					{
						GameBridge.Log("p20_arm skip reason=not_home scene=" + GameBridge.ActiveSceneName());
						flag = false;
					}
				}
				else if (EnterRoom.ConfigInject && P20.TryConfigArm(data, slot, decryptSlot))
				{
					flag = true;
				}
				else if (data == null || data.Length < 2 || slot < 0 || roomId < 0)
				{
					flag = false;
				}
				else
				{
					string text2 = new UTF8Encoding(false).GetString(data).TrimStart(new char[] { '\ufeff', ' ', '\t', '\r', '\n' });
					string text3;
					if (text2.Length > 1 && text2[0] == '{')
					{
						object obj = null;
						try
						{
							obj = GameBridge.DeserializeSave(text2, out text3);
						}
						catch
						{
						}
						if (obj != null)
						{
							return P20.ArmInto(text2, slot, roomId, srcHint);
						}
					}
					int num = ((decryptSlot >= 0) ? decryptSlot : slot);
					byte[] array;
					if (SaveStore.TryDecrypt(data, num, out array, out text3))
					{
						flag = P20.ArmInto(new UTF8Encoding(false).GetString(array), slot, roomId, srcHint);
					}
					else
					{
						GameBridge.Log("p3_arm fail reason=decrypt slot=" + num.ToString());
						flag = false;
					}
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("p3_arm fail err=" + ex.GetType().Name);
				flag = false;
			}
			return flag;
		}

		// Token: 0x06000319 RID: 793 RVA: 0x00045E30 File Offset: 0x00044030
		private static void AbortNoSelect(int cur)
		{
			try
			{
				GameBridge.Log("select_invalid abort=1 select=" + cur.ToString());
				P20._injectLive = false;
				try
				{
					GameBridge.Log("inject_live=0 why=auto");
				}
				catch
				{
				}
				bool flag = false;
				try
				{
					flag = GameBridge.IsActiveScene("S_RoomScene");
				}
				catch
				{
				}
				if (!P20._urdRestored || flag)
				{
					P20._urdPending = true;
					GuestSession.Active = true;
					GuestSession.HostMode = false;
					GuestSession.UrDPending = true;
					GameBridge.Log("guest_session=1 urd_pending=1 reason=select_invalid");
				}
				else
				{
					P20._urdPending = false;
					GuestSession.Clear(true, "select_invalid");
				}
				P20._urdRestored = P20._urdRestored || !P20._urdPending;
				P20.ClearPendingArm("select_invalid");
				try
				{
					P20.Disarm("select_invalid");
				}
				catch
				{
				}
				P20.ForceUnlock("select_invalid");
				if (!P20._injectLive)
				{
					GameBridge.Log("save_unlock force=1 reason=select_invalid");
				}
				else
				{
					GameBridge.Log("save_unlock force=0 reason=room");
				}
				try
				{
					EnterOverlay.ShowToast("未选中房间");
				}
				catch
				{
				}
				P20._flow = P20.Flow.None;
			}
			catch
			{
			}
		}

		// Token: 0x0600031A RID: 794 RVA: 0x00045F70 File Offset: 0x00044170
		private static GameObject FindFader(out string src, out string st, out float alpha)
		{
			src = "none";
			st = "none";
			alpha = -1f;
			string[] array = new string[] { "RoomScreenFaderView", "RoomScreenFaderPresenter", "RoomScreenFaderInstaller" };
			for (int i = 0; i < array.Length; i++)
			{
				try
				{
					Type type = GameBridge.T(array[i]);
					if (!(type == null))
					{
						Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
						if (il2CppReferenceArray != null && il2CppReferenceArray.Length != 0)
						{
							int j = 0;
							while (j < il2CppReferenceArray.Length)
							{
								UnityEngine.Object @object = null;
								try
								{
									@object = il2CppReferenceArray[j];
								}
								catch
								{
									goto IL_00DC;
								}
								goto IL_0086;
								IL_00DC:
								j++;
								continue;
								IL_0086:
								if (@object == null)
								{
									goto IL_00DC;
								}
								Component component = @object as Component;
								GameObject gameObject = ((component == null) ? null : component.gameObject);
								if (!(gameObject == null))
								{
									src = ((i == 0) ? "type" : "presenter");
									P20.ReadFaderState(gameObject, out st, out alpha);
									return gameObject;
								}
								goto IL_00DC;
							}
						}
					}
				}
				catch
				{
				}
			}
			try
			{
				Type type2 = GameBridge.T("GameObject");
				Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray2 = ((type2 == null) ? null : Resources.FindObjectsOfTypeAll(Il2CppType.From(type2)));
				int num = 0;
				while (il2CppReferenceArray2 != null && num < il2CppReferenceArray2.Length)
				{
					GameObject gameObject2 = il2CppReferenceArray2[num] as GameObject;
					if (!(gameObject2 == null) && gameObject2.name != null && gameObject2.name.IndexOf("Fader", 5) >= 0)
					{
						src = "name";
						P20.ReadFaderState(gameObject2, out st, out alpha);
						return gameObject2;
					}
					num++;
				}
			}
			catch
			{
			}
			return null;
		}

		// Token: 0x0600031B RID: 795 RVA: 0x0004613C File Offset: 0x0004433C
		private static void ReadFaderState(GameObject go, out string st, out float alpha)
		{
			bool activeSelf = go.activeSelf;
			float num = -1f;
			try
			{
				Type type = GameBridge.T("Image");
				Component component = ((type == null) ? null : go.GetComponent(Il2CppType.From(type)));
				if (component != null)
				{
					num = Convert.ToSingle(GameBridge.Prop(component, "alpha"));
				}
			}
			catch
			{
			}
			if (num < 0f)
			{
				try
				{
					Type type2 = GameBridge.T("CanvasGroup");
					Component component2 = ((type2 == null) ? null : go.GetComponent(Il2CppType.From(type2)));
					if (component2 != null)
					{
						num = Convert.ToSingle(GameBridge.Prop(component2, "alpha"));
					}
				}
				catch
				{
				}
			}
			st = (activeSelf ? "active" : "inactive");
			alpha = num;
		}

		// Token: 0x0600031C RID: 796 RVA: 0x0004621C File Offset: 0x0004441C
		private static string _pushReason()
		{
			try
			{
				if (!P20.EnterGateNow())
				{
					return "gate";
				}
			}
			catch
			{
			}
			return "api";
		}

		// Token: 0x0600031D RID: 797 RVA: 0x00046254 File Offset: 0x00044454
		public static bool EnterGateNow()
		{
			string text = "none";
			string text2 = "none";
			float num = -1f;
			bool flag = false;
			int num2 = 0;
			int num3 = -1;
			try
			{
				GameObject gameObject = P20.FindFader(out text, out text2, out num);
				if (gameObject != null)
				{
					flag = !gameObject.activeSelf || (num >= 0f && num <= 0.01f);
				}
				else
				{
					text = "none";
					int num4 = 0;
					try
					{
						Type type = GameBridge.T("RoomItemObjectHandler");
						if (type != null)
						{
							Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
							num4 = ((il2CppReferenceArray == null) ? 0 : il2CppReferenceArray.Length);
						}
					}
					catch
					{
					}
					int num5 = -1;
					try
					{
						object hostUrd = FurnitureSync.HostUrd;
						num5 = FurnitureSync.CountList((hostUrd == null) ? null : GameBridge.Prop(hostUrd, "UserRoomItemPlacementDataList"));
					}
					catch
					{
					}
					num2 = num4;
					num3 = num5;
					flag = num5 <= 0 || num4 >= (int)((double)num5 * 0.9);
					string.Concat(new string[]
					{
						" fallback=density handlers=",
						num4.ToString(),
						" expect=",
						num5.ToString(),
						" ratio=0.95"
					});
				}
			}
			catch
			{
				flag = true;
			}
			if (DateTime.UtcNow >= P20._gateLogAt)
			{
				P20._gateLogAt = DateTime.UtcNow.AddSeconds(1.0);
				string text3 = ((num < 0f) ? "-" : num.ToString("0.00"));
				if (text == "none")
				{
					GameBridge.Log("enter_gate fader=none" + ((num3 < 0) ? " fallback=unknown" : (" fallback=density handlers=" + num2.ToString() + " expect=" + num3.ToString() + " ratio=0.95")) + " ok=" + ((flag) ? 1 : 0).ToString());
				}
				else
				{
					GameBridge.Log(string.Concat(new string[]
					{
						"enter_gate fader=",
						text2,
						" alpha=",
						text3,
						" fader_src=",
						text,
						" ok=",
						((flag) ? 1 : 0).ToString()
					}));
				}
			}
			return flag;
		}

		// Token: 0x0600031E RID: 798 RVA: 0x000464CC File Offset: 0x000446CC
		public static bool ResolveGuestSlot(out int slot, out int roomId, out string via)
		{
			slot = -1;
			roomId = -1;
			via = "none";
			bool flag;
			try
			{
				string text = SaveStore.DefaultDir();
				int num = -1;
				try
				{
					GameBridge.TryReadCurrentSelectUserRoomId(out num);
				}
				catch
				{
				}
				if (num >= 0)
				{
					for (int i = 0; i <= 63; i++)
					{
						if (SlotInjector.RoomIdOfSlot(i) == num && File.Exists(Path.Combine(text, "RoomSaveDataV2_" + i.ToString() + ".bin")))
						{
							slot = i;
							roomId = num;
							via = "select";
							break;
						}
					}
					if (slot < 0 && num <= 63 && File.Exists(Path.Combine(text, "RoomSaveDataV2_" + num.ToString() + ".bin")))
					{
						slot = num;
						roomId = num;
						via = "select_file";
					}
				}
				if (slot < 0)
				{
					int num2 = RoomProbe.ResolveCurrentSlot();
					if (num2 >= 0 && File.Exists(Path.Combine(text, "RoomSaveDataV2_" + num2.ToString() + ".bin")))
					{
						int num3 = SlotInjector.RoomIdOfSlot(num2);
						if (num3 < 0)
						{
							try
							{
								int num4;
								if (RoomProbe.TryReadSelectRoomId(out num4) && num4 >= 0)
								{
									num3 = num4;
								}
							}
							catch
							{
							}
						}
						if (num3 >= 0)
						{
							slot = num2;
							roomId = num3;
							via = "probe";
						}
					}
				}
				if (slot < 0)
				{
					int numR = -1;
					try { if (!RoomProbe.TryReadSelectRoomId(out numR)) numR = -1; } catch { numR = -1; }
					if (numR >= 0)
					{
						for (int i = 0; i <= 63; i++)
						{
							if (!File.Exists(Path.Combine(text, "RoomSaveDataV2_" + i.ToString() + ".bin"))) continue;
							if (SlotInjector.RoomIdOfSlot(i) == numR) { slot = i; roomId = numR; via = "roomid"; break; }
						}
						if (slot < 0 && numR <= 63 && File.Exists(Path.Combine(text, "RoomSaveDataV2_" + numR.ToString() + ".bin")))
						{
							slot = numR;
							roomId = numR;
							via = "roomid";
						}
					}
				}
				if (slot < 0)
				{
					string why = (num >= 0) ? "probe" : "read";
					int has0 = File.Exists(Path.Combine(text, "RoomSaveDataV2_0.bin")) ? 1 : 0;
					GameBridge.Log("arm_noslot reason=" + why + " select=" + num.ToString() +
						" roomId=" + roomId.ToString() + " has0=" + has0.ToString());
					GameBridge.Log("p3_slot via=none reason=no_select select=" + num.ToString());
					P20.AbortNoSelect(num);
					flag = false;
				}
				else
				{
					GameBridge.Log("slot_valid slot=" + slot.ToString() + " via=" + via + " file=1");
					GameBridge.Log(string.Concat(new string[]
					{
						"p3_slot via=",
						via,
						" slot=",
						slot.ToString(),
						" roomid=",
						roomId.ToString(),
						" select=",
						num.ToString()
					}));
					GameBridge.Log(string.Concat(new string[]
					{
						"slot_audit slot=",
						slot.ToString(),
						" room=",
						roomId.ToString(),
						" via=",
						via
					}));
					flag = true;
				}
			}
			catch
			{
				flag = false;
			}
			return flag;
		}

		// Token: 0x0600031F RID: 799 RVA: 0x000466CC File Offset: 0x000448CC
		public static byte[] MemorySnapshot(int slot, out string why)
		{
			why = "-";
			byte[] array;
			try
			{
				object obj = P20.Repo();
				IntPtr intPtr = ((obj == null) ? IntPtr.Zero : P20.DatasPtr(obj));
				object obj2 = ((intPtr == IntPtr.Zero) ? null : GameBridge.ManagedListFor(intPtr, GameBridge.T("RoomSaveDataV2")));
				if (obj2 == null)
				{
					why = "no_datas";
					array = null;
				}
				else
				{
					object obj3 = null;
					for (int i = 0; i < 256; i++)
					{
						object item = P20.GetItem(obj2, i);
						if (item == null)
						{
							break;
						}
						int num;
						GameBridge.SaveRoomId(item, out num);
						if (num == slot)
						{
							obj3 = item;
							break;
						}
					}
					if (obj3 == null)
					{
						why = "slot_missing";
						array = null;
					}
					else
					{
						string text2;
						string text = GameBridge.SerializeCurrent(obj3, out text2);
						if (string.IsNullOrEmpty(text))
						{
							why = text2 ?? "serialize_fail";
							array = null;
						}
						else
						{
							why = "memory";
							array = new UTF8Encoding(false).GetBytes(text);
						}
					}
				}
			}
			catch (Exception ex)
			{
				why = ex.GetType().Name;
				array = null;
			}
			return array;
		}

		// Token: 0x06000320 RID: 800 RVA: 0x000467D8 File Offset: 0x000449D8
		private static bool ArmPrecheck(int slot)
		{
			try
			{
				string text;
				int num;
				string text2;
				string text3;
				if (!SaveStore.TrySelectWriteDir(out text, out num, out text2, out text3))
				{
					GameBridge.Log("arm_block reason=dir_" + (text3 ?? "unknown") + " accounts=" + num.ToString());
					SaveBlockPatch.GateHits |= 2;
					try
					{
						EnterOverlay.ShowToast("检测到多个账号目录，请指定");
					}
					catch
					{
					}
					return false;
				}
				GameBridge.Log("arm_dir via=" + (text2 ?? "-") + " accounts=" + num.ToString());
			}
			catch (Exception ex)
			{
				GameBridge.Log("arm_block reason=dir_ex_" + ex.GetType().Name);
				return false;
			}
			int num2 = -1;
			try
			{
				GameBridge.TryReadCurrentSelectUserRoomId(out num2);
			}
			catch
			{
			}
			if (num2 <= 0)
			{
				GameBridge.Log("arm_block reason=select_invalid");
				SaveBlockPatch.GateHits |= 4;
				return false;
			}
			int num3 = -1;
			try
			{
				string text;
				object obj;
				int num4;
				string text4;
				if (GameBridge.ExpLoadSlotSave(slot, out obj, out text, out num4, out text4))
				{
					num3 = GameBridge.SaveItemCount(obj);
				}
			}
			catch
			{
			}
			if (num3 <= 0)
			{
				GameBridge.Log("arm_block reason=slot_empty slot=" + slot.ToString());
				SaveBlockPatch.GateHits |= 8;
				return false;
			}
			int num5 = -1;
			try
			{
				num5 = SlotInjector.RoomIdOfSlot(slot);
			}
			catch
			{
			}
			if (num5 != num2)
			{
				GameBridge.Log(string.Concat(new string[]
				{
					"arm_block reason=select_mismatch slot=",
					slot.ToString(),
					" room=",
					num5.ToString(),
					" sel=",
					num2.ToString()
				}));
				SaveBlockPatch.GateHits |= 16;
				return false;
			}
			return true;
		}

		// Token: 0x06000321 RID: 801 RVA: 0x000469A8 File Offset: 0x00044BA8
		private static void LogPlacementOrder(object urd)
		{
			try
			{
				if (urd != null)
				{
					IList list = GameBridge.Prop(urd, "UserRoomItemPlacementDataList") as IList;
					if (list != null)
					{
						int count = list.Count;
						Dictionary<string, int> dictionary = new Dictionary<string, int>();
						string[] array = new string[count];
						int[] array2 = new int[count];
						for (int i = 0; i < count; i++)
						{
							object obj = list[i];
							object obj2 = ((obj == null) ? null : GameBridge.Prop(obj, "RoomItemPlacementId"));
							string text = ((obj2 == null) ? null : (GameBridge.Prop(obj2, "Id") as string));
							dictionary[text ?? ("#" + i.ToString())] = i;
							object obj3 = ((obj == null) ? null : GameBridge.Prop(obj, "ParentRoomItemPlacementId"));
							array[i] = ((obj3 == null) ? null : (GameBridge.Prop(obj3, "Id") as string));
						}
						int num = 0;
						int num2 = 0;
						bool[] array3 = new bool[count];
						for (int j = 0; j < count; j++)
						{
							int num3 = 0;
							string text2 = array[j];
							int num4 = 0;
							int num5;
							while (!string.IsNullOrEmpty(text2) && num4++ < 64 && dictionary.TryGetValue(text2, out num5))
							{
								if (num5 > j)
								{
									num2++;
								}
								if (array3[num5])
								{
									break;
								}
								text2 = array[num5];
								num3++;
							}
							array2[j] = num3;
							if (num3 > num)
							{
								num = num3;
							}
							array3[j] = true;
						}
						GameBridge.Log(string.Concat(new string[]
						{
							"order_fail=",
							num2.ToString(),
							" maxdepth=",
							num.ToString(),
							" n=",
							count.ToString()
						}));
					}
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000322 RID: 802 RVA: 0x00046B7C File Offset: 0x00044D7C
		private static bool ArmInto(string json, int slot, int roomId, string source)
		{
			bool flag;
			try
			{
				if (!P20.ArmPrecheck(slot))
				{
					flag = false;
				}
				else
				{
					/* RepoSavePatch removed */
					try
					{
						SelectGuardPatch.Ensure();
					}
					catch
					{
					}
					P20._panelClosed = false;
					P20._moveNoop = false;
					P20._idsLogged = false;
					P20._stallSince = DateTime.MinValue;
					P20._stallHandlers = -1;
					P20._stallLoadSince = DateTime.MinValue;
					P20._stallShown = false;
					P20._stallCount = 0;
					P20._browseOnly = false;
					P20._stallKind = null;
					P20._directMissing = false;
					P20._roomSeenAt = DateTime.MinValue;
					P20._slowBannerShown = false;
					P20._placedChangeAt = DateTime.MinValue;
					P20._handlersChangeAt = DateTime.MinValue;
					P20._leaving = false;
					P20._leaveBlack = false;
					P20._leaveUnloaded = false;
					P20._leavePendingCheck = false;
					P20._leaveNoop = 0;
					P20._leaveResetSent = false;
					P20._leaveTries = 0;
					P20._loadIgnoreSince = DateTime.MinValue;
					P20._loadIgnored = false;
					P20._lastReady = false;
					if (P20._armed)
					{
						P20.Restore("re-arm");
					}
					P20._armSlot = slot;
					P20._armRoomId = roomId;
					P20._armNoSelect = true;
					P20._armFromMemory = true;
					P20._shaBefore = P20.ContentShaSlot(slot);
					try
					{
						string text = Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + slot.ToString() + ".bin");
						if (File.Exists(text))
						{
						}
					}
					catch
					{
					}
					GameBridge.Log(string.Concat(new string[]
					{
						"p20_arm key=",
						source ?? "-",
						" armed=0 sha=",
						P20._shaBefore,
						" slot=",
						slot.ToString(),
						" select=",
						P20.SelStr()
					}));
					string text2 = Regex.Replace(Regex.Replace(json, "\"UserRoomId\"\\s*:\\s*\\{\\s*\"Index\"\\s*:\\s*-?\\d+", "\"UserRoomId\":{\"Index\":" + roomId.ToString(), 0, TimeSpan.FromSeconds(2.0)), "\"LocalFileSlot\"\\s*:\\s*\\{\\s*\"SlotId\"\\s*:\\s*-?\\d+", "\"LocalFileSlot\":{\"SlotId\":" + slot.ToString(), 0, TimeSpan.FromSeconds(2.0));
					int num = 0;
					string text3;
					object obj = GameBridge.DeserializeSave(P20.SanitizeSubAvatars(text2, out num), out text3);
					if (obj == null)
					{
						GameBridge.Log("sanitize fail err=" + (text3 ?? "-"));
						GameBridge.Log("p3_arm fail reason=deserialize err=" + text3);
						flag = false;
					}
					else
					{
						P20._lastUrd = GameBridge.UserRoomDataOf(obj);
						P20.LogPlacementOrder(P20._lastUrd);
						int num3;
						int num2 = GameBridge.SaveRoomId(obj, out num3);
						if (num2 != roomId || num3 != slot)
						{
							GameBridge.Log(string.Concat(new string[]
							{
								"p3_arm fail reason=id room=",
								num2.ToString(),
								" slot=",
								num3.ToString(),
								" select=",
								P20.SelStr()
							}));
							if (!P20._assemblyRetryDone)
							{
								P20._assemblyRetryDone = true;
								int num4 = -1;
								try
								{
									string text4 = SaveStore.DefaultDir();
									int num5 = -1;
									try
									{
										num5 = GameBridge.Snapshot(P20._lastUrd).Item3;
									}
									catch
									{
									}
									for (int i = 0; i <= 26; i++)
									{
										if (i != slot)
										{
											string text5 = Path.Combine(text4, "RoomSaveDataV2_" + i.ToString() + ".bin");
											if (File.Exists(text5))
											{
												int num6 = -1;
												try
												{
													byte[] array;
													string text6;
													if (SaveStore.TryDecrypt(File.ReadAllBytes(text5), i, out array, out text6) && array != null)
													{
														object obj2 = GameBridge.DeserializeSave(new UTF8Encoding(false).GetString(array), out text6);
														object obj3 = ((obj2 == null) ? null : GameBridge.UserRoomDataOf(obj2));
														if (obj3 != null)
														{
															num6 = GameBridge.Snapshot(obj3).Item3;
														}
													}
												}
												catch
												{
												}
												GameBridge.Log(string.Concat(new string[]
												{
													"assembly_retry_pick slot=",
													i.ToString(),
													" base=",
													num6.ToString(),
													" want=",
													num5.ToString(),
													" reason=clean"
												}));
												num4 = i;
												break;
											}
										}
									}
								}
								catch
								{
								}
								if (num4 >= 0)
								{
									GameBridge.Log(string.Concat(new string[]
									{
										"assembly_retry slot=",
										num4.ToString(),
										" from=",
										slot.ToString(),
										" reason=base_mismatch"
									}));
									try
									{
										P20.ExitNow("assembly_retry");
									}
									catch
									{
									}
									try
									{
										P20.ArmFile(Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + num4.ToString() + ".bin"), "assembly_retry");
									}
									catch
									{
									}
									return false;
								}
							}
							GameBridge.Log("assembly_retry fail slot=" + slot.ToString());
							flag = false;
						}
						else
						{
							GameBridge.Log("guest_slot=" + slot.ToString() + " room=" + roomId.ToString());
							GameBridge.Log("temp_disabled=1");
							if (!P20.PreinjectBackup(slot))
							{
								flag = false;
							}
							else
							{
								P20.CaptureOrigCur();
								string text7;
								if (!P20.SwapRepoAt(obj, slot, roomId, out text7))
								{
										GameBridge.Log("p20_replace=fail " + text7);
										return false;
								}
								P20._armed = true;
								P20._injectLive = true;
								P20._repoRestored = false;
								P20._urdRestored = false;
								P20._urdPending = false;
								P20._urdExpect = P20._oldCount;
								P20._urdReloadPushed = false;
								P20._urdTries = 0;
								P20._urdHold = false;
								P20._urdTryAt = DateTime.MinValue;
								P20._urdNoTargetLogged = false;
								P20._loadedLogged = false;
								P20._maxPlaced = 0;
								P20._nextProgressAt = DateTime.MinValue;
								P20._expectItems = GameBridge.SaveItemCount(obj);
								P20._expectHandlers = ((P20._expectItems >= 0) ? (P20._expectItems + 4) : (-1));
								P20._okStableN = 0;
								P20._okStableAt = DateTime.MinValue;
								P20._selEnterDone = false;
								P20._enterStartAt = DateTime.MinValue;
								P20._enterConfirmAt = DateTime.MinValue;
								P20._enterTries = 0;
								P20._enterWaitLogAt = DateTime.MinValue;
								P20._abortWhy = null;
								P20._lateN = 0;
								P20._eaStartLogged = false;
								P20._eaGateLogged = false;
								P20._eaPushAt = DateTime.MinValue;
								P20._eaStageAt = DateTime.MinValue;
								P20._eaStage = 0;
								P20._eaRelaxLogged = false;
								P20._eaDrainLogged = false;
								P20._editPushed = false;
								P20._uiForceHidden = false;
								P20._uiProbeAt = DateTime.MinValue;
								P20._uiProbeN = 0;
								P20._entered = false;
								P20._exitDone = false;
								P20._roomSeen = false;
								P20._editSeen = false;
								P20._roomStableAt = DateTime.MinValue;
								P20._armedAt = DateTime.UtcNow;
								P20._watchdogFired = false;
								P20._editGoneFrames = 0;
								P20._dlgPrev = false;
								P20._guestName = P20.SaveName(obj);
								GameBridge.Log(string.Concat(new string[]
								{
									"p20_arm key=",
									source ?? "-",
									" armed=1 slot=",
									slot.ToString(),
									" roomid=",
									roomId.ToString(),
									" select=",
									P20.SelStr()
								}));
								object obj4 = GameBridge.Prop(obj, "UserRoomDataWrapper");
								bool flag2 = false;
								string text8 = null;
								if (obj4 != null)
								{
									try
									{
										object obj5;
										flag2 = GameBridge.CachePut(num2, obj4, out obj5, out text8);
										P20._origWrapper = obj5;
									}
									catch (Exception ex)
									{
										text8 = ex.GetType().Name;
									}
								}
								GameBridge.Log(string.Concat(new string[]
								{
									"p20_cache=",
									flag2 ? "ok" : "fail",
									" roomid=",
									roomId.ToString(),
									" key=",
									num2.ToString(),
									" slot=",
									slot.ToString(),
									" ",
									text8 ?? "-"
								}));
								GameBridge.Log("p20_select=keep sel=" + P20.SelStr() + " via=p2p");
								GameBridge.Log(string.Concat(new string[]
								{
									"p20_io slot=",
									slot.ToString(),
									" content_sha_before=",
									P20._shaBefore,
									" content_sha_after=",
									P20.ContentShaSlot(slot),
									" io=0"
								}));
								flag = true;
							}
						}
					}
				}
			}
			catch (Exception ex2)
			{
				GameBridge.Log("p3_arm=fail err=" + ex2.GetType().Name + ": " + ex2.Message);
				flag = false;
			}
			return flag;
		}

		// Token: 0x06000323 RID: 803 RVA: 0x00047650 File Offset: 0x00045850
		private static string SelStr()
		{
			try
			{
				int num;
				if (GameBridge.TryReadCurrentSelectUserRoomId(out num))
				{
					return num.ToString();
				}
			}
			catch
			{
			}
			return "-";
		}

		// Token: 0x06000324 RID: 804 RVA: 0x0004768C File Offset: 0x0004588C
		private static bool SwapRepoAt(object save, int slot, int roomId, out string detail)
		{
			detail = null;
			object obj = P20.Repo();
			if (obj == null)
			{
				detail = "repo_null";
				return false;
			}
			IntPtr intPtr = P20.DatasPtr(obj);
			if (intPtr == IntPtr.Zero)
			{
				detail = "datas_null";
				return false;
			}
			Type type = GameBridge.T("RoomSaveDataV2");
			object obj2 = GameBridge.ManagedListFor(intPtr, type);
			if (obj2 == null)
			{
				detail = "wrap_null";
				return false;
			}
			string text = "none";
			for (int i = 0; i < 256; i++)
			{
				object item = P20.GetItem(obj2, i);
				if (item == null)
				{
					break;
				}
				int num;
				GameBridge.SaveRoomId(item, out num);
				if (num == slot)
				{
					P20._oldIndex = i;
					P20._oldObj = item;
					text = "slot";
					break;
				}
			}
			int num2;
			if (P20._oldIndex < 0)
			{
				for (int j = 0; j < 256; j++)
				{
					object item2 = P20.GetItem(obj2, j);
					if (item2 == null)
					{
						break;
					}
					if (GameBridge.SaveRoomId(item2, out num2) == roomId)
					{
						P20._oldIndex = j;
						P20._oldObj = item2;
						text = "roomid";
						break;
					}
				}
			}
			if (P20._oldIndex < 0)
			{
				detail = "field_copy_fail_id";
				return false;
			}
			GameBridge.Log(string.Concat(new string[]
			{
				"p20_match via=",
				text,
				" index=",
				P20._oldIndex.ToString(),
				" slot=",
				slot.ToString(),
				" roomid=",
				roomId.ToString()
			}));
			int num3 = GameBridge.SaveRoomId(P20._oldObj, out num2);
			P20._oldCount = ((P20._oldObj != null) ? GameBridge.SaveItemCount(P20._oldObj) : (-1));
			GameBridge.Log("p20_old_count slot=" + slot.ToString() + " items=" + P20._oldCount.ToString());
			P20.SnapshotFields(P20._oldObj);
			string text2;
			if (!P20.CopyFieldsInPlace(P20._oldObj, save, out text2))
			{
				detail = "field_copy_fail " + (text2 ?? "-");
				return false;
			}
			int num5;
			int num4 = GameBridge.SaveRoomId(P20._oldObj, out num5);
			GameBridge.Log(string.Concat(new string[]
			{
				"p20_replace slot=",
				slot.ToString(),
				" index=",
				P20._oldIndex.ToString(),
				" ok=1 field_copy=1 old_roomid=",
				num3.ToString(),
				" new_roomid=",
				num4.ToString(),
				" new_slot=",
				num5.ToString(),
				" io=0"
			}));
			if (num4 != roomId || num5 != slot)
			{
				detail = "field_copy_fail_id";
				return false;
			}
			return true;
		}

		// Token: 0x06000325 RID: 805 RVA: 0x00047908 File Offset: 0x00045B08
		private static void P221Set(string stage, string text)
		{
			if (P20._p221Stage == stage)
			{
				return;
			}
			P20._p221Stage = stage;
			P20._p221Fail = false;
			P20._p221RetryOverride = null;
			P20._p222HeldAt = DateTime.MinValue;
			if (text == null)
			{
				EnterOverlay.Hide();
			}
			else
			{
				EnterOverlay.SetKeep(true);
				EnterOverlay.ShowFull(text);
			}
			GameBridge.Log(string.Concat(new string[]
			{
				"p221_overlay stage=",
				stage,
				" show=",
				((text != null) ? 1 : 0).ToString(),
				" text=",
				text ?? "-"
			}));
		}

		// Token: 0x06000326 RID: 806 RVA: 0x000479A0 File Offset: 0x00045BA0
		private static bool RoomLoading(out string why)
		{
			why = "-";
			try
			{
				int sceneCount = SceneManager.sceneCount;
				for (int i = 0; i < sceneCount; i++)
				{
					Scene sceneAt = SceneManager.GetSceneAt(i);
					if (sceneAt.IsValid())
					{
						string text = sceneAt.name ?? "";
						if (text == "S_RoomScene" && !sceneAt.isLoaded)
						{
							why = "room_not_loaded";
							return true;
						}
						if (text.IndexOf("Loading", 4) >= 0)
						{
							why = "scene_" + text;
							return true;
						}
					}
				}
			}
			catch
			{
			}
			try
			{
				Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(GameObject)));
				if (il2CppReferenceArray != null)
				{
					int j = 0;
					while (j < il2CppReferenceArray.Length)
					{
						UnityEngine.Object @object = null;
						try
						{
							@object = il2CppReferenceArray[j];
						}
						catch
						{
							goto IL_01E3;
						}
						goto IL_00C4;
						IL_01E3:
						j++;
						continue;
						IL_00C4:
						if (@object == null)
						{
							goto IL_01E3;
						}
						GameObject gameObject = @object.TryCast<GameObject>();
						if (gameObject == null)
						{
							goto IL_01E3;
						}
						string text2 = gameObject.name ?? "";
						if ((text2.IndexOf("ProgressLoadingObject", 4) >= 0 || text2.IndexOf("Loading", 4) >= 0) && gameObject.activeInHierarchy)
						{
							bool flag = false;
							try
							{
								string text3;
								flag = P20._expectItems >= 0 && GameBridge.PlacedRoomObjectCount(out text3) >= P20._expectItems;
							}
							catch
							{
							}
							if (flag && (text2.IndexOf("MiniLoadingParent", 4) >= 0 || text2.IndexOf("ControlLoadingBytesObject", 4) >= 0))
							{
								if (P20._loadIgnoreSince == DateTime.MinValue)
								{
									P20._loadIgnoreSince = DateTime.UtcNow;
								}
								if ((DateTime.UtcNow - P20._loadIgnoreSince).TotalSeconds >= 10.0)
								{
									if (!P20._loadIgnored)
									{
										P20._loadIgnored = true;
										GameBridge.Log("loading_ignored why=" + text2);
										goto IL_01E3;
									}
									goto IL_01E3;
								}
							}
							why = "go_" + text2;
							return true;
						}
						goto IL_01E3;
					}
				}
			}
			catch
			{
			}
			return false;
		}

		// Token: 0x06000327 RID: 807 RVA: 0x00047C14 File Offset: 0x00045E14
		private static void P221TryFail(bool enterSide, string stage)
		{
			if (P20._stallShown || P20._stallKind == "no_handlers")
			{
				DateTime utcNow = DateTime.UtcNow;
				if (utcNow >= P20._failSuppressAt)
				{
					P20._failSuppressAt = utcNow.AddSeconds(5.0);
					GameBridge.Log("enter_fail_suppressed=stall stage=" + (stage ?? "-") + " kind=" + (P20._stallKind ?? "-"));
				}
				return;
			}
			string text;
			if (!P20.RoomLoading(out text))
			{
				P20._p222HeldAt = DateTime.MinValue;
				P20.P221ShowFail(enterSide, stage);
				return;
			}
			P20._p221Fail = true;
			if (P20._p222HeldAt == DateTime.MinValue)
			{
				P20._p222HeldAt = DateTime.UtcNow;
			}
			double totalSeconds = (DateTime.UtcNow - P20._p222HeldAt).TotalSeconds;
			if (totalSeconds >= 60.0)
			{
				GameBridge.Log("p222_fail_force why=" + (text ?? "-") + " held=" + ((int)totalSeconds).ToString());
				P20._p222HeldAt = DateTime.MinValue;
				P20.P221ShowFail(enterSide, "p222_fail_force");
				return;
			}
			if (DateTime.UtcNow >= P20._p222HoldAt)
			{
				P20._p222HoldAt = DateTime.UtcNow.AddSeconds(1.0);
				GameBridge.Log(string.Concat(new string[]
				{
					"p222_fail_hold loading=1 why=",
					text ?? "-",
					" stage=",
					stage,
					" held_s=",
					((int)totalSeconds).ToString()
				}));
			}
		}

		// Token: 0x06000328 RID: 808 RVA: 0x00047DA4 File Offset: 0x00045FA4
		public static void NoteRecvStart()
		{
			try
			{
				FurnitureSync.OnRecvStart();
			}
			catch
			{
			}
			P20._p221Stage = "recv";
			P20._p221Fail = false;
			P20._p221At = DateTime.UtcNow;
			EnterOverlay.SetKeep(true);
			EnterOverlay.ShowFull("正在接收房主房间数据… 请不要操作");
			GameBridge.Log("p221_overlay stage=recv show=1 text=-");
		}

		// Token: 0x06000329 RID: 809 RVA: 0x00047E00 File Offset: 0x00046000
		public static void RecvFail(string why)
		{
			string text = ((why == "no_select") ? "请先在房间列表选中一个房间再重试" : "接收房主房间数据失败");
			P20.P221ShowFailCore(true, "recv_fail", text, why, delegate
			{
				P3Link.GuestRetry();
			});
		}

		// Token: 0x0600032A RID: 810 RVA: 0x00047E53 File Offset: 0x00046053
		private static void P221ShowFail(bool enterSide, string stage)
		{
			P20.P221ShowFailCore(enterSide, stage, enterSide ? "进入房主房间失败" : "返回原房失败", null, null);
		}

		// Token: 0x0600032B RID: 811 RVA: 0x00047E70 File Offset: 0x00046070
		private static void P221ShowFailCore(bool enterSide, string stage, string title, string why, Action retryOverride = null)
		{
			P20._p221Stage = stage;
			P20._p221EnterSide = enterSide;
			P20._p221Fail = true;
			P20._p221RetryOverride = retryOverride;
			string text = (title ?? "失败") + "\n点重试将还原并重试";
			try
			{
				EnterOverlay.ContinueClicked = delegate
				{
					try
					{
						EnterOverlay.Hide();
					}
					catch
					{
					}
					GameBridge.Log("p221_fail stage=" + stage + " btn=retry");
					Action p221RetryOverride = P20._p221RetryOverride;
					P20._p221RetryOverride = null;
					if (p221RetryOverride != null)
					{
						try
						{
							p221RetryOverride.Invoke();
						}
						catch
						{
						}
						return;
					}
					if (enterSide && P20._enterRetryN >= 1)
					{
						GameBridge.Log("retry_abort=1 tries=2");
						P20.AbortEnter("retry");
						return;
					}
					P20._enterRetryN++;
					P20._flow = P20.Flow.None;
					P20._autoListAt = DateTime.MinValue;
					P20._entered = false;
					try
					{
						P20.Restore("retry", true);
					}
					catch
					{
					}
					if (enterSide)
					{
						P20.EnterFlow("retry");
						return;
					}
					P20._exitDone = false;
					P20.ExitFlow("retry");
				};
				EnterOverlay.StayClicked = delegate
				{
					try
					{
						EnterOverlay.Hide();
					}
					catch
					{
					}
					GameBridge.Log("p221_fail stage=" + stage + " btn=leave");
					P20._p221RetryOverride = null;
					try
					{
						P20.Restore("leave", true);
					}
					catch
					{
					}
					try
					{
						string text2;
						string text3;
						GameBridge.PushMoveToTitleRequest(out text2, out text3);
					}
					catch
					{
					}
					try
					{
						string text2;
						string text3;
						GameBridge.PushTitleSequenceNext(out text3, out text2);
					}
					catch
					{
					}
					P20._flow = P20.Flow.None;
					try
					{
						P20.Disarm("p221_leave");
					}
					catch
					{
					}
				};
				EnterOverlay.SetKeep(true);
				EnterOverlay.ShowExitFailure(text, "重试", "返回大厅");
				GameBridge.Log("p221_fail stage=" + stage + " btn=show" + (string.IsNullOrEmpty(why) ? "" : (" why=" + why)));
			}
			catch
			{
			}
		}

		// Token: 0x0600032C RID: 812 RVA: 0x00047F4C File Offset: 0x0004614C
		private static bool AnyRoomScene()
		{
			try
			{
				if (GameBridge.IsSceneLoaded("S_RoomScene"))
				{
					return true;
				}
				int sceneCount = SceneManager.sceneCount;
				for (int i = 0; i < sceneCount; i++)
				{
					Scene sceneAt = SceneManager.GetSceneAt(i);
					if (sceneAt.IsValid() && sceneAt.isLoaded && sceneAt.name == "S_RoomScene")
					{
						return true;
					}
				}
			}
			catch
			{
			}
			return false;
		}

		// Token: 0x0600032D RID: 813 RVA: 0x00047FC4 File Offset: 0x000461C4

		// Token: 0x0600032E RID: 814 RVA: 0x000480B4 File Offset: 0x000462B4

		// Token: 0x0600032F RID: 815 RVA: 0x000481F4 File Offset: 0x000463F4
		private static void ShowStallUI(string kind)
		{
			P20._stallKind = kind;
			string text = ((kind == "no_handlers") ? "该房间的编辑层未就绪（未检测到可编辑对象），可继续等待、仅浏览或返回大厅。" : ((kind == "slow") ? "加载缓慢，可继续等待或仅浏览。不是联机失败。" : "可能是该房间使用了未安装/缺失的资源，或房间过大加载超时。不是联机失败。"));
			if (P20._stallCount >= 3)
			{
				text += " 建议换房间。";
			}
			if (P20._directMissing)
			{
				text += " 当前游戏版本不支持直连编辑入口，请更新 mod。";
			}
			EnterOverlay.WaitClicked = delegate
			{
				P20._stallShown = false;
				P20._stallSince = DateTime.MinValue;
				P20._stallLoadSince = DateTime.MinValue;
				P20._noHandlerSince = DateTime.MinValue;
				P20._stallKind = null;
				try
				{
					EnterOverlay.Hide();
				}
				catch
				{
				}
			};
			EnterOverlay.BrowseClicked = delegate
			{
				P20._browseOnly = true;
				P20._stallShown = false;
				P20._stallKind = null;
				P20._flow = P20.Flow.None;
				try
				{
					EnterOverlay.Hide();
				}
				catch
				{
				}
				try
				{
					EnterOverlay.ShowBanner("未进入编辑");
				}
				catch
				{
				}
			};
			EnterOverlay.LeaveClicked = delegate
			{
				P20._browseOnly = true;
				P20._stallShown = false;
				P20._stallKind = null;
				P20._leaving = true;
				P20._leaveStartedAt = DateTime.UtcNow;
				P20._leaveNextAt = DateTime.MinValue;
				P20._leaveTries = 0;
				P20._leaveBlack = false;
				P20._leaveUnloaded = false;
				P20._leavePendingCheck = false;
				P20._leaveNoop = 0;
				P20._leaveResetSent = false;
				P20._flow = P20.Flow.None;
				GameBridge.Log("stall_leave start");
				try
				{
					EnterOverlay.Hide();
				}
				catch
				{
				}
			};
			try
			{
				EnterOverlay.ShowStall("房间资源未加载完成", text, "继续等待", "仅浏览房间", "返回大厅");
			}
			catch
			{
			}
		}

		// Token: 0x06000330 RID: 816 RVA: 0x000482F8 File Offset: 0x000464F8
		private static void LeaveTick()
		{
			DateTime utcNow = DateTime.UtcNow;
			bool flag = GameBridge.IsActiveScene("S_HomeScene");
			bool flag2 = GameBridge.IsActiveScene("S_TitleScene");
			string text = GameBridge.ActiveSceneName();
			bool flag3 = !string.IsNullOrEmpty(text) && text != "-" && text != "?" && text != "Unknown";
			if (flag || flag2)
			{
				P20._leaving = false;
				P20._leavePendingCheck = false;
				P20._flow = P20.Flow.None;
				P20._restorePending = false;
				P20._restoreBypass = true;
				try
				{
					P20.Restore("stall_leave_done", false);
				}
				catch
				{
				}
				finally
				{
					P20._restoreBypass = false;
				}
				GameBridge.Log("restore_force=leave scene=" + text);
				if (GameBridge.IsSceneLoaded("S_RoomScene"))
				{
					P20.BeginUnloadV2("leave_done");
				}
				GameBridge.Log(string.Concat(new string[]
				{
					"stall_leave ok=1 stage=done scene=",
					text,
					" try=",
					P20._leaveTries.ToString(),
					" noop=",
					P20._leaveNoop.ToString()
				}));
				return;
			}
			if (P20._leaveBlack)
			{
				return;
			}
			double totalSeconds = (utcNow - P20._leaveStartedAt).TotalSeconds;
			if (P20._leavePendingCheck)
			{
				P20._leavePendingCheck = false;
				if (GameBridge.ActiveSceneHandle() == P20._leaveH0 && !(GameBridge.ActiveSceneName() != P20._leaveS0))
				{
					P20._leaveNoop++;
					if (utcNow >= P20._leaveLogAt)
					{
						P20._leaveLogAt = utcNow.AddSeconds(1.0);
						GameBridge.Log(string.Concat(new string[]
						{
							"stall_leave push_noop n=",
							P20._leaveNoop.ToString(),
							" try=",
							P20._leaveTries.ToString(),
							" scene=",
							text
						}));
					}
				}
			}
			if (P20._leaveUnloaded && !flag3 && P20._leaveUnloadAt != DateTime.MinValue && (utcNow - P20._leaveUnloadAt).TotalSeconds >= 5.0)
			{
				P20._leaveBlack = true;
				P20._leaving = false;
				GameBridge.Log("stall_leave black=1 stage=black scene=" + (text ?? "-"));
				try
				{
					EnterOverlay.SetKeep(true);
				}
				catch
				{
				}
				try
				{
					EnterOverlay.ShowFull("画面异常，请重启游戏");
				}
				catch
				{
				}
				return;
			}
			if (utcNow >= P20._leaveNextAt)
			{
				P20._leaveNextAt = utcNow.AddSeconds(0.5);
				P20._leaveTries++;
				P20._leaveH0 = GameBridge.ActiveSceneHandle();
				P20._leaveS0 = GameBridge.ActiveSceneName();
				string text2;
				string text3;
				bool flag4 = GameBridge.PushMoveToTitleRequest(out text2, out text3);
				P20._leavePendingCheck = true;
				if (utcNow >= P20._leaveLogAt)
				{
					P20._leaveLogAt = utcNow.AddSeconds(1.0);
					GameBridge.Log(string.Concat(new string[]
					{
						"stall_leave stage=push push=",
						((flag4) ? 1 : 0).ToString(),
						" via=",
						text2 ?? "-",
						" err=",
						text3 ?? "-",
						" n=",
						P20._leaveTries.ToString(),
						" elapsed=",
						((int)totalSeconds).ToString()
					}));
				}
			}
			bool flag5 = GameBridge.IsSceneLoaded("S_HomeScene") || GameBridge.IsSceneLoaded("S_TitleScene");
			if (totalSeconds >= 20.0 && flag5 && !P20._leaveUnloaded)
			{
				P20._leaving = false;
				GameBridge.Log(string.Concat(new string[]
				{
					"stall_leave stage=fail reason=home_not_active scene=",
					text,
					" elapsed=",
					((int)totalSeconds).ToString(),
					" noop=",
					P20._leaveNoop.ToString()
				}));
				try
				{
					EnterOverlay.SetKeep(false);
				}
				catch
				{
				}
				try
				{
					EnterOverlay.ShowToast("返回大厅失败，可继续浏览或重启");
				}
				catch
				{
				}
				return;
			}
			if (totalSeconds >= 5.0 && !P20._leaveUnloaded && flag3 && !flag5)
			{
				P20._leaveUnloaded = true;
				P20._leaveUnloadAt = utcNow;
				P20.BeginUnloadV2("stall_leave");
				GameBridge.Log("stall_leave stage=unload via=v2 scene=" + text);
				P20._leaveNextAt = DateTime.MinValue;
				return;
			}
			if (totalSeconds >= 12.0 && !P20._leaveResetSent && flag3 && GameBridge.IsActiveScene("S_RoomScene"))
			{
				P20._leaveResetSent = true;
				GameBridge.Log("reset_room skip reason=x2_forbidden");
			}
			if (totalSeconds >= 15.0 && flag3 && !flag5)
			{
				P20._leaving = false;
				GameBridge.Log("stall_leave stage=fail reason=no_home scene=" + text + " noop=" + P20._leaveNoop.ToString());
				try
				{
					EnterOverlay.SetKeep(false);
				}
				catch
				{
				}
				try
				{
					EnterOverlay.ShowToast("返回大厅失败，可继续浏览或重启");
				}
				catch
				{
				}
			}
		}

		// Token: 0x06000331 RID: 817 RVA: 0x00048824 File Offset: 0x00046A24
		private static void LogIds(int placedNow)
		{
			try
			{
				int num = -1;
				try
				{
					num = ((P20._oldObj != null) ? GameBridge.SaveItemCount(P20._oldObj) : (-1));
				}
				catch
				{
				}
				int num2 = -1;
				int num3 = -1;
				try
				{
					Type type = GameBridge.T("RoomItemObjectHandler");
					if (type != null)
					{
						Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(type));
						if (il2CppReferenceArray != null)
						{
							num3 = 0;
							HashSet<string> hashSet = new HashSet<string>(StringComparer.Ordinal);
							int i = 0;
							while (i < il2CppReferenceArray.Length)
							{
								UnityEngine.Object @object = null;
								try
								{
									@object = il2CppReferenceArray[i];
								}
								catch
								{
									goto IL_00C7;
								}
								goto IL_0071;
								IL_00C7:
								i++;
								continue;
								IL_0071:
								if (@object == null)
								{
									goto IL_00C7;
								}
								object obj = GameBridge.Prop(@object, "UserRoomItemPlacementData");
								if (obj == null)
								{
									goto IL_00C7;
								}
								object obj2 = GameBridge.Prop(obj, "RoomItemPlacementId");
								object obj3 = ((obj2 == null) ? null : GameBridge.Prop(obj2, "Id"));
								if (obj3 != null)
								{
									num3++;
									hashSet.Add(obj3.ToString());
									goto IL_00C7;
								}
								goto IL_00C7;
							}
							num2 = hashSet.Count;
						}
					}
				}
				catch
				{
				}
				if (num2 >= 0 && num3 >= 0)
				{
					int num4 = Math.Max(0, num3 - num2);
					int num5 = ((num >= 0) ? Math.Max(0, num - num2) : 0);
					GameBridge.Log(string.Concat(new string[]
					{
						"p20_ids placed=",
						placedNow.ToString(),
						" repo=",
						num.ToString(),
						" dup=",
						num4.ToString(),
						" missing=",
						num5.ToString(),
						" distinct=",
						num2.ToString(),
						" handlers=",
						num3.ToString(),
						" proxy=0"
					}));
				}
				else
				{
					int num6 = ((num >= 0 && placedNow > num) ? (placedNow - num) : 0);
					int num7 = ((num >= 0 && num > placedNow) ? (num - placedNow) : 0);
					GameBridge.Log(string.Concat(new string[]
					{
						"p20_ids placed=",
						placedNow.ToString(),
						" repo=",
						num.ToString(),
						" dup=",
						num6.ToString(),
						" missing=",
						num7.ToString(),
						" proxy=1"
					}));
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000332 RID: 818 RVA: 0x00048ABC File Offset: 0x00046CBC
		private static int CountCanvases(out int colorish)
		{
			colorish = 0;
			int num = 0;
			try
			{
				Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Canvas)));
				if (il2CppReferenceArray != null)
				{
					int i = 0;
					while (i < il2CppReferenceArray.Length)
					{
						Canvas canvas = null;
						try
						{
							canvas = il2CppReferenceArray[i].TryCast<Canvas>();
						}
						catch
						{
							goto IL_00CD;
						}
						goto IL_003E;
						IL_00CD:
						i++;
						continue;
						IL_003E:
						if (canvas == null || canvas.gameObject == null || !canvas.gameObject.activeInHierarchy)
						{
							goto IL_00CD;
						}
						try
						{
							if (canvas.gameObject.scene.name == "S_RoomEditScene")
							{
								goto IL_00CD;
							}
						}
						catch
						{
						}
						num++;
						string text = canvas.gameObject.name ?? "";
						if (text.IndexOf("Color", 5) >= 0 || text.IndexOf("Shape", 5) >= 0)
						{
							colorish++;
							goto IL_00CD;
						}
						goto IL_00CD;
					}
				}
			}
			catch
			{
			}
			return num;
		}

		// Token: 0x06000333 RID: 819 RVA: 0x00048BD4 File Offset: 0x00046DD4
		private static int CountCanvases(List<string> names)
		{
			int num2;
			try
			{
				Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Canvas)));
				int num = 0;
				if (il2CppReferenceArray != null)
				{
					int i = 0;
					while (i < il2CppReferenceArray.Length)
					{
						Canvas canvas = null;
						try
						{
							canvas = il2CppReferenceArray[i].TryCast<Canvas>();
						}
						catch
						{
							goto IL_00A5;
						}
						goto IL_0038;
						IL_00A5:
						i++;
						continue;
						IL_0038:
						if (canvas == null || canvas.gameObject == null || !canvas.gameObject.activeInHierarchy)
						{
							goto IL_00A5;
						}
						try
						{
							if (canvas.gameObject.scene.name == "S_RoomEditScene")
							{
								goto IL_00A5;
							}
						}
						catch
						{
						}
						num++;
						if (names != null && names.Count < 8)
						{
							names.Add(canvas.gameObject.name);
							goto IL_00A5;
						}
						goto IL_00A5;
					}
				}
				num2 = num;
			}
			catch
			{
				num2 = 0;
			}
			return num2;
		}

		// Token: 0x06000334 RID: 820 RVA: 0x00048CCC File Offset: 0x00046ECC

		// Token: 0x06000335 RID: 821 RVA: 0x00048DE4 File Offset: 0x00046FE4

		// Token: 0x06000336 RID: 822 RVA: 0x00048E54 File Offset: 0x00047054

		// Token: 0x06000337 RID: 823 RVA: 0x00048F04 File Offset: 0x00047104

		// Token: 0x06000338 RID: 824 RVA: 0x00049688 File Offset: 0x00047888

		// Token: 0x06000339 RID: 825 RVA: 0x000498FC File Offset: 0x00047AFC

		// Token: 0x0600033A RID: 826 RVA: 0x00049AC4 File Offset: 0x00047CC4
		private static void LogUiDump()
		{
			try
			{
				Il2CppReferenceArray<UnityEngine.Object> il2CppReferenceArray = Resources.FindObjectsOfTypeAll(Il2CppType.From(typeof(Canvas)));
				int num = 0;
				List<string> list = new List<string>();
				if (il2CppReferenceArray != null)
				{
					int i = 0;
					while (i < il2CppReferenceArray.Length)
					{
						Canvas canvas = null;
						try
						{
							canvas = il2CppReferenceArray[i].TryCast<Canvas>();
						}
						catch
						{
							goto IL_0080;
						}
						goto IL_003A;
						IL_0080:
						i++;
						continue;
						IL_003A:
						if (canvas == null || canvas.gameObject == null || !canvas.gameObject.activeInHierarchy)
						{
							goto IL_0080;
						}
						num++;
						if (list.Count < 8)
						{
							list.Add(canvas.gameObject.name);
							goto IL_0080;
						}
						goto IL_0080;
					}
				}
				GameBridge.Log("p20_ui_dump canvases=" + num.ToString() + " names=" + string.Join(",", list.ToArray()));
			}
			catch
			{
			}
		}

		// Token: 0x0600033B RID: 827 RVA: 0x00049BAC File Offset: 0x00047DAC
		private static void OverlayTick()
		{
			try
			{
				string text;
				// d290: a stale recv_fail overlay over a session that is already armed and live in the edit
				// scene (duplicate SNAP -> arm_fail) must clear itself instead of sitting on screen forever.
				if (P20._p221Fail && P20._p221Stage == "recv_fail" && P3Link.GuestActive && P20._armed &&
					GameBridge.IsEditSceneLoaded() && !P20.RoomLoading(out text))
				{
					GameBridge.Log("p221_fail_clear reason=edit_live stage=recv_fail");
					P20.P221Set("none", null);
					P20._p221RetryOverride = null;
					P20._p221At = DateTime.MinValue;
				}
				if (GameBridge.IsEditSceneLoaded() && P20._p221EnterSide && (P20._flow == P20.Flow.EditPush || P20._editPushed) && (P20._p221Stage != "none" || P20._p221Fail) && !P20.RoomLoading(out text))
				{
					P20.P221Set("none", null);
					P20._p221RetryOverride = null;
					P20._p221At = DateTime.MinValue;
					P20._flow = P20.Flow.None;
					if (!P20._panelClosed)
					{
						P20._panelClosed = true;
						try
						{
							/* legacy panel removed */
						}
						catch
						{
						}
					}
					try
					{
						EnterOverlay.Hide();
					}
					catch
					{
					}
					GameBridge.Log("p222_win ok=1 edit=1 room_loading=0");
					if (!P20._p222WinLogged)
					{
						P20._p222WinLogged = true;
						GameBridge.Log("p222_keep_guest=1 session=" + SessionGate.Name + " role=" + (P3Link.GuestActive ? "guest" : "host") + " guard=" + (SaveFileGuard.Armed ? 1 : 0));
					}
					if (P3Link.GuestActive)
					{
						GameBridge.Log("p2p_path=guest inject=1 stage=win");
					}
				}
				else if (!(P20._p221Stage == "none"))
				{
					if (!P20._p221Fail && !(P20._p221Stage == "enter_fail") && !(P20._p221Stage == "exit_fail") && !(P20._p221Stage == "timeout") && !(P20._p221Stage == "recv_fail"))
					{
						DateTime utcNow = DateTime.UtcNow;
						if (P20._p221At != DateTime.MinValue)
						{
							double totalSeconds = (utcNow - P20._p221At).TotalSeconds;
							if (P20._p221Stage == "recv")
							{
								if (totalSeconds >= 150.0)
								{
									P20.RecvFail("recv_timeout");
									return;
								}
							}
							else if (totalSeconds >= 120.0)
							{
								P20.P221TryFail(P20._p221EnterSide, "timeout");
								return;
							}
						}
						bool flag = GameBridge.IsEditSceneLoaded();
						bool flag2 = GameBridge.IsActiveScene("S_HomeScene");
						bool flag3 = GameBridge.IsActiveScene("S_TitleScene");
						bool flag4 = P20.AnyRoomScene();
						string p221Stage = P20._p221Stage;
						if (!(p221Stage == "loading"))
						{
							if (!(p221Stage == "ready"))
							{
								if (!(p221Stage == "entering"))
								{
									if (!(p221Stage == "wait_edit"))
									{
										if (!(p221Stage == "exiting"))
										{
											goto IL_030A;
										}
										if (flag2 || P20._flow == P20.Flow.None)
										{
											P20.P221Set("none", null);
											goto IL_030A;
										}
										goto IL_030A;
									}
								}
								else
								{
									if (flag)
									{
										P20.P221Set("none", null);
										goto IL_030A;
									}
									if (P20._expectItems <= 0)
									{
										goto IL_030A;
									}
									int num = -1;
									try
									{
										num = GameBridge.PlacedRoomObjectCount(out text);
									}
									catch
									{
									}
									if (num < P20._expectItems || P20.RoomLoading(out text))
									{
										goto IL_030A;
									}
									P20.P221Set("wait_edit", null);
									try
									{
										EnterOverlay.ShowBanner("房间已载入，等待编辑界面");
										goto IL_030A;
									}
									catch
									{
										goto IL_030A;
									}
								}
								if (flag)
								{
									P20.P221Set("none", null);
									goto IL_030A;
								}
								goto IL_030A;
							}
						}
						else
						{
							if (!flag3 && (!flag2 || flag4))
							{
								goto IL_030A;
							}
							P20.P221Set("ready", null);
							try
							{
								EnterOverlay.ShowBanner("可以点击进入");
								goto IL_030A;
							}
							catch
							{
								goto IL_030A;
							}
						}
						if (flag4)
						{
							P20.P221Set("entering", "正在进入…");
						}
						IL_030A:;
					}
				}
			}
			catch
			{
			}
		}

		// Token: 0x0600033C RID: 828 RVA: 0x00049F8C File Offset: 0x0004818C
		public static void EnterFlow(string key)
		{
			if (P20.PushLocked)
			{
				GameBridge.Log("push_locked=1");
				return;
			}
			try
			{
				P20._p221EnterSide = true;
				P20._p221At = DateTime.UtcNow;
				P20._roomSeen = false;
				P20.P221Set("loading", "加载中，请不要操作");
				if (GameBridge.IsEditSceneLoaded())
				{
					GameBridge.Log("p24_leave_room ok=0 reason=edit scene=" + GameBridge.ActiveSceneName());
					GameBridge.Log("p3_enter ok=0 reason=edit_scene");
					P20.P221TryFail(true, "enter_fail");
				}
				else
				{
					string text = GameBridge.ActiveSceneName();
					if (text == "S_RoomScene")
					{
						int num = ((P20._pendingSlot >= 0) ? P20._pendingSlot : ((P20._armSlot >= 0) ? P20._armSlot : (-1)));
						GameBridge.Log("p3_enter reenter slot=" + num.ToString());
						P20.InjectReenter(num);
					}
					else if (text == "S_HomeScene")
					{
						P20._unloadTried = false;
						P20._unloadFallback = false;
						P20._flow = P20.Flow.HomeArm;
						P20._flowDeadline = DateTime.UtcNow.AddSeconds(10.0);
					}
					else
					{
						GameBridge.Log("p24_home ok=0 reason=not_home scene=" + text);
						P20.P221TryFail(true, "enter_fail");
					}
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("p24_leave_room ok=0 err=" + ex.GetType().Name);
			}
		}

		// Token: 0x0600033D RID: 829 RVA: 0x0004A0F8 File Offset: 0x000482F8
		public static void Restore(string why)
		{
			P20.Restore(why, false);
		}

		// Token: 0x1700002A RID: 42
		// (get) Token: 0x0600033E RID: 830 RVA: 0x0004A104 File Offset: 0x00048304
		public static bool RoomBusy
		{
			get
			{
				bool flag;
				try
				{
					flag = GameBridge.IsActiveScene("S_RoomScene");
				}
				catch
				{
					flag = false;
				}
				return flag;
			}
		}

		// Token: 0x0600033F RID: 831 RVA: 0x0004A134 File Offset: 0x00048334
		public static void Restore(string why, bool keepArmed)
		{
			if (!P20._armed)
			{
				return;
			}
			if (P20._tempMode)
			{
				string text = why ?? "";
				bool flag = text == "leave" || text == "stall_leave" || text == "exit" || text == "manual_reset" || text == "load_fail" || text == "stall_leave_done";
				bool flag2 = false;
				try
				{
					flag2 = GameBridge.IsActiveScene("S_RoomScene") || GameBridge.IsSceneLoaded("S_RoomScene");
				}
				catch
				{
				}
				if (flag && !flag2)
				{
					P20._tempPhase = "leave";
					TempSlot.Cleanup(why);
					P20._tempMode = false;
					P20._tempLeavePending = false;
					P20._armed = false;
					P20._injectLive = false;
					try
					{
						GameBridge.Log("inject_live=0 why=auto");
					}
					catch
					{
					}
					P20._restored = false;
					P20._armSlot = -1;
					P20._armRoomId = -1;
					return;
				}
				P20._tempLeavePending = true;
				GameBridge.Log("temp_slot cleanup defer why=" + text + " inRoom=" + ((flag2) ? 1 : 0).ToString());
				return;
			}
			else
			{
				if (keepArmed && P20._restored)
				{
					return;
				}
				string text2 = why ?? "";
				bool flag3 = P20._restoreBypass || text2 == "edit_exit" || text2 == "edit_closed" || text2 == "manual_reset" || text2 == "stall_leave" || (!GameBridge.IsEditSceneLoaded() && P20._editPushed);
				if (P20.RoomBusy && !flag3)
				{
					P20._restorePending = true;
					P20._restorePendingAt = DateTime.UtcNow;
					P20._restoreWhy = why;
					P20._restoreKeep = keepArmed;
					GameBridge.Log("p20_restore_defer busy=1 why=" + (why ?? "-"));
					return;
				}
				if (P20.RoomBusy && flag3)
				{
					string text3 = ((text2 == "stall_leave") ? "leave" : ((text2 == "edit_exit" || text2 == "edit_closed") ? "edit_exit" : null));
					if (text3 != null)
					{
						GameBridge.Log("restore_force=" + text3 + " scene=" + GameBridge.ActiveSceneName());
					}
				}
				P20._repoRestored = false;
				P20._urdRestored = false;
				try
				{
					string text4 = P20.ContentShaSlot(P20._armSlot);
					string text5 = P20.FileStamp(P20._armSlot);
					bool flag4 = false;
					if (P20._oldObj != null && P20._origFields != null)
					{
						flag4 = true;
						using (Dictionary<string, object>.Enumerator enumerator = P20._origFields.GetEnumerator())
						{
							while (enumerator.MoveNext())
							{
								KeyValuePair<string, object> keyValuePair = enumerator.Current;
								if (keyValuePair.Value != null && !GameBridge.SetProp(P20._oldObj, keyValuePair.Key, keyValuePair.Value))
								{
									flag4 = false;
								}
							}
							goto IL_032B;
						}
					}
					if (P20._oldIndex >= 0 && P20._oldObj != null)
					{
						object obj = P20.Repo();
						IntPtr intPtr = ((obj == null) ? IntPtr.Zero : P20.DatasPtr(obj));
						object obj2 = ((intPtr == IntPtr.Zero) ? null : GameBridge.ManagedListFor(intPtr, typeof(object)));
						if (obj2 == null)
						{
							obj2 = GameBridge.ManagedListFor(intPtr, GameBridge.T("RoomSaveDataV2"));
						}
						flag4 = obj2 != null && P20.SetItem(obj2, P20._oldIndex, P20._oldObj);
					}
					else
					{
						flag4 = P20._oldObj == null;
					}
					IL_032B:
					bool flag5 = false;
					string text6;
					if (P20._origWrapper != null)
					{
						try
						{
							object obj3;
							flag5 = GameBridge.CachePut(P20._armRoomId, P20._origWrapper, out obj3, out text6);
						}
						catch
						{
						}
					}
					bool flag6 = P20._armNoSelect || (P20._origSelect >= 0 && P20.SelectMemory(P20._origSelect, out text6));
					string text7 = P20.ContentShaSlot(P20._armSlot);
					GameBridge.Log(string.Concat(new string[]
					{
						"p20_restore slot=",
						P20._armSlot.ToString(),
						" ok=",
						((flag4) ? 1 : 0).ToString(),
						" cache=",
						((flag5) ? 1 : 0).ToString(),
						" select=",
						((flag6) ? 1 : 0).ToString(),
						" why=",
						why ?? "-",
						" sha_before=",
						text4,
						" sha_after=",
						text7,
						" file_before=",
						text5,
						" file_after=",
						P20.FileStamp(P20._armSlot),
						" disk=0"
					}));
					bool flag7 = text2 == "abort" || text2 == "retry" || text2 == "re-arm" || text2 == "v2";
					bool flag8 = false;
					try
					{
						flag8 = (SaveBlockPatch.GateHits & 30) == 30;
					}
					catch
					{
					}
					GameBridge.Log("gate_mask=" + SaveBlockPatch.GateHits.ToString());
					if (!flag7 && flag8)
					{
						GameBridge.Log("restore_rebuild skip=1 why=" + (text2 ?? "-"));
						GameBridge.Log("no_rollback=1 gate=hit");
					}
					else if (!flag7)
					{
						GameBridge.Log("no_rollback gate=miss");
						flag7 = true;
					}
					int num = -1;
					string text8 = "none";
					string text9 = null;
					if (flag7)
					{
						try
						{
							num = GameBridge.DeletePlacedItems(out text8, out text9);
						}
						catch (Exception ex)
						{
							text9 = ex.GetType().Name;
						}
					}
					bool flag9 = false;
					string text10 = null;
					if (P20._oldObj != null || P20._origCur != null)
					{
						if (GameBridge.IsActiveScene("S_RoomScene"))
						{
							flag9 = P20.RestoreUrd(out text10);
							P20._urdRestored = flag9;
							P20._urdPending = !flag9;
						}
						else
						{
							P20._urdRestored = false;
								P20._urdPending = true;
							text10 = "not_in_room";
						}
						GameBridge.Log(string.Concat(new string[]
						{
							"p20_restore_urd ok=",
							((flag9) ? 1 : 0).ToString(),
							" expect_items=",
							((P20._urdExpect >= 0) ? P20._urdExpect : P20._origCurItems).ToString(),
							" have_items=",
							P20.CurrentItemsNow().ToString(),
							" pending=",
							((P20._urdPending) ? 1 : 0).ToString(),
							" err=",
							text10 ?? "-"
						}));
						object obj4 = null;
						if (flag7)
						{
							try
							{
								obj4 = ((P20._oldObj != null) ? GameBridge.UserRoomDataOf(P20._oldObj) : P20._origCur);
							}
							catch
							{
							}
						}
						bool flag10 = false;
						string text11 = null;
						object obj5 = null;
						if (obj4 != null)
						{
							try
							{
								flag10 = GameBridge.RestoreItemsFromUrd(obj4, out text11, out obj5);
							}
							catch
							{
							}
						}
						string text12 = "-";
						try
						{
							int num2;
							if (obj5 != null && GameBridge.TryReadUniTaskStatus(obj5, out num2, out text6))
							{
								text12 = ((num2 == 0) ? "pending" : ((num2 == 1) ? "ok" : ((num2 == 2) ? ("faulted:" + GameBridge.UniTaskException(obj5)) : ("canceled" + num2.ToString()))));
							}
						}
						catch
						{
						}
						int num3 = -1;
						try
						{
							num3 = GameBridge.PlacedRoomObjectCount(out text6);
						}
						catch
						{
						}
						int num4 = -1;
						try
						{
							GameBridge.TryReadCurrentSelectUserRoomId(out num4);
						}
						catch
						{
						}
						int num5 = -1;
						try
						{
							num5 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
						}
						catch
						{
						}
						int num6 = ((P20._expectHandlers > 0) ? P20._expectHandlers : ((P20._expectItems > 0) ? (P20._expectItems + 4) : (-1)));
						string[] array = new string[20];
						array[0] = "restore_rebuild del=";
						array[1] = num.ToString();
						array[2] = " restore=";
						array[3] = ((flag10) ? 1 : 0).ToString();
						array[4] = " via=";
						array[5] = text8 ?? "-";
						array[6] = " placed_after=";
						array[7] = num3.ToString();
						array[8] = " select=";
						array[9] = num4.ToString();
						array[10] = " handlers_after=";
						array[11] = num5.ToString();
						array[12] = " rebuild_ok=";
						array[13] = num5.ToString();
						array[14] = "/";
						array[15] = num6.ToString();
						array[16] = " ut=";
						array[17] = text12;
						array[18] = " err=";
						int num7 = 19;
						string text13;
						if ((text13 = text11) == null)
						{
							text13 = text9 ?? "-";
						}
						array[num7] = text13;
						GameBridge.Log(string.Concat(array));
					}
					else if (!P20._urdNoTargetLogged)
					{
						P20._urdNoTargetLogged = true;
						GameBridge.Log("save_hold_all=1 paths=6");
						GameBridge.Log("save_block_hold reason=urd_missing no_target=1 blocked=1 ret=fake_ok");
					}
					P20._repoRestored = P20._oldObj != null && flag4;
					P20._restored = true;
					if (!keepArmed)
					{
						P20._armed = false;
						P20._restored = false;
						P20._armNoSelect = false;
						P20._armFromMemory = false;
					}
				}
				catch (Exception ex2)
				{
					GameBridge.Log("restore_skip n=1 reason=" + ex2.GetType().Name);
					GameBridge.Log("p20_restore=fail err=" + ex2.GetType().Name);
				}
				return;
			}
		}

		// Token: 0x06000340 RID: 832 RVA: 0x0004AB0C File Offset: 0x00048D0C
		public static bool ExitNow(string why)
		{
			if (P20.PushLocked)
			{
				GameBridge.Log("push_locked=1");
				return false;
			}
			if (P20._exitDone)
			{
				return false;
			}
			P20.ExitFlow(why);
			return true;
		}

		// Token: 0x06000341 RID: 833 RVA: 0x0004AB34 File Offset: 0x00048D34
		private static void OwnExpect(out int items, out int handlers)
		{
			items = -1;
			handlers = -1;
			try
			{
				int num = ((P20._armSlot >= 0) ? P20._armSlot : ((P20._origSelect >= 0) ? P20._origSelect : (-1)));
				object obj;
				string text;
				int num2;
				string text2;
				if (GameBridge.ExpLoadSlotSave(num, out obj, out text, out num2, out text2))
				{
					items = GameBridge.SaveItemCount(obj);
					if (items < 0) items = 0;
				}
				if (DateTime.UtcNow >= P20._ownExpectLogAt)
				{
					P20._ownExpectLogAt = DateTime.UtcNow.AddSeconds(1.0);
					GameBridge.Log("own_expect slot=" + num.ToString() + " items=" + items.ToString());
				}
			}
			catch
			{
			}
			if (items >= 0)
			{
				handlers = items + 4;
				return;
			}
			GameBridge.Log("own_expect load_fail reason=exp_load");
		}

		// Token: 0x06000342 RID: 834 RVA: 0x0004ABD4 File Offset: 0x00048DD4
		private static void LogExitFinal()
		{
			int num = -1;
			int num2 = -1;
			int num3 = -1;
			int num4 = -1;
			int num5 = -1;
			try
			{
				num = GameBridge.CountLoadedRooms();
			}
			catch
			{
			}
			int num6;
			try
			{
				num2 = GameBridge.CountInstallers(out num6);
			}
			catch
			{
			}
			try
			{
				string text;
				num3 = GameBridge.PlacedRoomObjectCount(out text);
			}
			catch
			{
			}
			try
			{
				num4 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
			}
			catch
			{
			}
			try
			{
				GameBridge.TryReadCurrentSelectUserRoomId(out num5);
			}
			catch
			{
			}
			GameBridge.Log("select_restore=" + num5 + " ok=" + ((num5 >= 0) ? 1 : 0));
			string[] array = new string[12];
			array[0] = "exit_final rooms=";
			array[1] = num.ToString();
			array[2] = " inst=";
			array[3] = num2.ToString();
			array[4] = " placed=";
			array[5] = num3.ToString();
			array[6] = " handlers=";
			array[7] = num4.ToString();
			array[8] = " select=";
			array[9] = num5.ToString();
			array[10] = " slot=";
			int num7 = 11;
			num6 = ((P20._armSlot >= 0) ? P20._armSlot : (-1));
			array[num7] = num6.ToString();
			GameBridge.Log(string.Concat(array));
			try
			{
				try { SaveFileGuard.VerifySlots(); } catch { }
				SessionGate.SetIdle("exit_room");
				GuestSession.Clear(true, "exit_room");
			}
			catch
			{
			}
			try
			{
				P3Link.ClearGuest();
			}
			catch
			{
			}
		}

		// Token: 0x06000343 RID: 835 RVA: 0x0004AD38 File Offset: 0x00048F38
		private static void ExitFlow(string why)
		{
			if (P20._exitDone)
			{
				return;
			}
			P20._exitDone = true;
			// d303: SetExiting fires ONCE per exit cycle. It used to run before the _exitDone guard, so every
			// re-trigger from the edit-gone detector re-entered SessionGate.Exiting (d302 log 05:26:47.731..55: 161x
			// 40ms spam) and the 12s watchdog force-reset the session mid-reenter (exit_timeout -> force_idle).
			try { SessionGate.SetExiting("exit_room"); } catch { }
			P20._editSeen = false;
			P20._editGoneFrames = 0;
			P20._eaStartedForRoom = false;
			P20._eaStopped = true;
			try
			{
				P20._p221EnterSide = false;
				P20._p221At = DateTime.UtcNow;
				ConfigHook.Suspended = true;
				P20._exitPreSince = DateTime.MinValue;
				GameBridge.Log("exit_chain_no_force=1");
				GameBridge.Log("drain_disabled=1 where=exit");
				GameBridge.Log("exit_suspend=1 why=" + (why ?? "-"));
				P20.P221Set("exiting", "正在退出…");
				P20.Restore("edit_exit", true);
				GameBridge.Log("p20_exit_restore ok=1 why=" + (why ?? "-"));
				string text;
				string text2;
				bool flag = GameBridge.PushMoveToTitleRequest(out text, out text2);
				P20._exitSceneGoneLogged = false;
				if (flag)
				{
					GameBridge.Log("exit_title push=1 via=" + (text ?? "-"));
				}
				GameBridge.Log(string.Concat(new string[]
				{
					"p26_exit_title push=",
					((flag) ? 1 : 0).ToString(),
					" via=",
					text ?? "-",
					string.IsNullOrEmpty(text2) ? "" : (" err=" + text2)
				}));
				P20._flow = P20.Flow.ExitTitleWait;
				P20._flowAt = DateTime.UtcNow;
				P20._flowDeadline = DateTime.UtcNow.AddSeconds(90.0);
				P20._flowTries = 0;
				P20._flowNext = DateTime.MinValue;
			}
			catch (Exception ex)
			{
				GameBridge.Log("p20_exit_home ok=0 err=" + ex.GetType().Name);
			}
		}

		// Token: 0x06000344 RID: 836 RVA: 0x0004AEDC File Offset: 0x000490DC
		private static void FlowTick()
		{
			if (P20._flow == P20.Flow.None)
			{
				return;
			}
			try
			{
				if (P20._flow == P20.Flow.ExitTitleWait || P20._flow == P20.Flow.ExitTitleNext || P20._flow == P20.Flow.ExitHomeWait || P20._flow == P20.Flow.ExitOwnRoom)
				{
					ConfigHook.Suspended = true;
				}
				DateTime utcNow = DateTime.UtcNow;
				switch (P20._flow)
				{
				case P20.Flow.MoveToTitleWait:
				{
					bool flag = GameBridge.IsSceneLoaded("S_TitleScene");
					bool flag2 = GameBridge.IsActiveScene("S_TitleScene");
					bool flag3 = GameBridge.IsActiveScene("S_HomeScene");
					if (flag || flag2 || flag3)
					{
						string[] array = new string[8];
						array[0] = "p26_title scene=";
						array[1] = GameBridge.ActiveSceneName();
						array[2] = " loaded=";
						int num = 3;
						int num2 = ((flag) ? 1 : 0);
						array[num] = num2.ToString();
						array[4] = " active=";
						int num3 = 5;
						num2 = ((flag2) ? 1 : 0);
						array[num3] = num2.ToString();
						array[6] = " flags=home=";
						int num4 = 7;
						num2 = ((flag3) ? 1 : 0);
						array[num4] = num2.ToString();
						GameBridge.Log(string.Concat(array));
						if (flag3)
						{
							P20._flow = P20.Flow.HomeArm;
							P20._flowDeadline = utcNow.AddSeconds(10.0);
						}
						else
						{
							P20._flow = P20.Flow.TitleNextPush;
							P20._flowTries = 0;
							P20._flowNext = DateTime.MinValue;
							P20._titleFallback = false;
						}
					}
					else if (utcNow >= P20._flowDeadline)
					{
						GameBridge.Log("p26_title fail reason=timeout scene=" + GameBridge.ActiveSceneName());
						P20.P221TryFail(true, "enter_fail");
						P20._flow = P20.Flow.None;
					}
					break;
				}
				case P20.Flow.TitleNextPush:
					if (GameBridge.IsActiveScene("S_HomeScene"))
					{
						GameBridge.Log("p26_home ok=1 via=title_next try=" + P20._flowTries.ToString());
						P20._unloadTried = false;
						P20._unloadFallback = false;
						P20._flow = P20.Flow.HomeArm;
						P20._flowDeadline = utcNow.AddSeconds(10.0);
					}
					else
					{
						if (P20._flowTries < 50 && utcNow >= P20._flowNext)
						{
							P20._flowTries++;
							P20._flowNext = utcNow.AddMilliseconds(100.0);
							string text;
							string text2;
							bool flag4 = GameBridge.PushTitleSequenceNext(out text, out text2);
							string[] array2 = new string[11];
							array2[0] = "p26_title_next n=";
							array2[1] = P20._flowTries.ToString();
							array2[2] = " ok=";
							int num5 = 3;
							int num2 = ((flag4) ? 1 : 0);
							array2[num5] = num2.ToString();
							array2[4] = " via=";
							array2[5] = text ?? "-";
							array2[6] = " scene=";
							array2[7] = GameBridge.ActiveSceneName();
							array2[8] = " handle=";
							int num6 = 9;
							num2 = GameBridge.ActiveSceneHandle();
							array2[num6] = num2.ToString();
							array2[10] = (string.IsNullOrEmpty(text2) ? "" : (" err=" + text2));
							GameBridge.Log(string.Concat(array2));
						}
						else if (P20._flowTries >= 50 && !P20._titleFallback)
						{
							P20._titleFallback = true;
							string text3;
							string text4;
							bool flag5 = GameBridge.ClickTitleStart(out text3, out text4);
							string[] array3 = new string[5];
							array3[0] = "p26_title_enter_fallback ok=";
							int num7 = 1;
							int num2 = ((flag5) ? 1 : 0);
							array3[num7] = num2.ToString();
							array3[2] = " via=";
							array3[3] = text3 ?? "-";
							array3[4] = (string.IsNullOrEmpty(text4) ? "" : (" err=" + text4));
							GameBridge.Log(string.Concat(array3));
							P20._flowDeadline = utcNow.AddSeconds(10.0);
						}
						if (utcNow >= P20._flowDeadline)
						{
							GameBridge.Log("p26_home fail reason=title timeout");
							P20.P221TryFail(true, "enter_fail");
							P20._flow = P20.Flow.None;
						}
					}
					break;
				case P20.Flow.HomeArm:
					if (!GameBridge.IsActiveScene("S_HomeScene"))
					{
						if (utcNow >= P20._flowDeadline)
						{
							P20._flow = P20.Flow.None;
						}
					}
					else
					{
						if (GameBridge.IsSceneLoaded("S_RoomScene"))
						{
							int num2;
							if (!P20._unloadTried)
							{
								P20._unloadTried = true;
								P20._unloadAt = utcNow;
								string text5;
								string text6;
								GameBridge.UnloadRoomSceneHandlers(out text5, out text6);
								string text7 = "unload_v2 via=handler loaded=";
								num2 = ((GameBridge.IsSceneLoaded("S_RoomScene")) ? 1 : 0);
								GameBridge.Log(text7 + num2.ToString() + " waited=0");
							}
							double totalSeconds = (utcNow - P20._unloadAt).TotalSeconds;
							if (GameBridge.IsSceneLoaded("S_RoomScene") && totalSeconds < 5.0)
							{
								if (DateTime.UtcNow >= P20._unloadLogAt)
								{
									P20._unloadLogAt = DateTime.UtcNow.AddSeconds(1.0);
									string text8 = "p26_unload wait=";
									num2 = (int)totalSeconds;
									GameBridge.Log(text8 + num2.ToString());
								}
								break;
							}
							if (GameBridge.IsSceneLoaded("S_RoomScene") && !P20._unloadFallback)
							{
								P20._unloadFallback = true;
								string text5;
								string text6;
								GameBridge.PushMoveToTitleRequest(out text6, out text5);
								try
								{
									SlotInjector.WriteSelectFile(EnterRoom.ReturnRoomId, out text5);
								}
								catch
								{
								}
								string text9 = "unload_v3=1 waited=";
								num2 = (int)totalSeconds;
								string text10 = num2.ToString();
								string text11 = " return_roomid=";
								num2 = EnterRoom.ReturnRoomId;
								GameBridge.Log(text9 + text10 + text11 + num2.ToString());
							}
							string text12 = "p26_unload scene=S_RoomScene ok=";
							num2 = ((!GameBridge.IsSceneLoaded("S_RoomScene")) ? 1 : 0);
							string text13 = num2.ToString();
							string text14 = " waited=";
							num2 = (int)totalSeconds;
							GameBridge.Log(text12 + text13 + text14 + num2.ToString());
						}
						else
						{
							int num8 = -1;
							try
							{
								string text5;
								num8 = GameBridge.PlacedRoomObjectCount(out text5);
							}
							catch
							{
							}
							if (num8 > 0 && !P20._unloadFallback)
							{
								P20._unloadFallback = true;
								GameBridge.Log("reset_room skip reason=x2_forbidden placed=" + num8.ToString());
							}
							if (DateTime.UtcNow >= P20._unloadLogAt)
							{
								P20._unloadLogAt = DateTime.UtcNow.AddSeconds(1.0);
								GameBridge.Log("p26_unload skip loaded=0 placed=" + num8.ToString());
							}
						}
						if (!P20._armFromMemory || !P20._armed)
						{
							int num9 = -1;
							int num10 = -1;
							string text15 = "none";
							try
							{
								P20.ResolveGuestSlot(out num9, out num10, out text15);
							}
							catch
							{
							}
							if (num9 < 0)
							{
								GameBridge.Log("p3_slot via=none reason=guest_slot");
								try
								{
									EnterOverlay.ShowBanner("未找到你的房间槽，无法自动进入");
								}
								catch
								{
								}
								P20.P221TryFail(true, "enter_fail");
								P20._flow = P20.Flow.None;
								break;
							}
							byte[] array4;
							int num11;
							int num12;
							if (!P3Link.GetLastSnapshot(out array4, out num11, out num12) || !P20.ArmBytes(array4, (num9 >= 0) ? num9 : num11, (num10 >= 0) ? num10 : num12, "p2p-cache", -1))
							{
								GameBridge.Log("p26_arm armed=0 reason=cache_missing");
								P20.P221TryFail(true, "enter_fail");
								P20._flow = P20.Flow.None;
								break;
							}
							GameBridge.Log(string.Concat(new string[]
							{
								"guest_slot=",
								num9.ToString(),
								" room=",
								num10.ToString(),
								" via=",
								text15 ?? "-"
							}));
							GameBridge.Log("p26_arm via=cache slot=" + P20._armSlot.ToString() + " roomid=" + P20._armRoomId.ToString());
						}
						else if (!P20._armFromMemory || !P20._armed)
						{
							GameBridge.Log("p26_arm armed=0 reason=missing");
							P20.P221TryFail(true, "enter_fail");
							P20._flow = P20.Flow.None;
							break;
						}
						if (P20._tempMode && P20._tempRoute != "home")
						{
							P20._flow = P20.Flow.None;
						}
						else
						{
							string[] array5 = new string[8];
							array5[0] = "p26_arm armed=";
							int num15 = 1;
							int num2 = ((P20._armed) ? 1 : 0);
							array5[num15] = num2.ToString();
							array5[2] = " slot=";
							array5[3] = P20._armSlot.ToString();
							array5[4] = " roomid=";
							array5[5] = P20._armRoomId.ToString();
							array5[6] = " via=";
							array5[7] = (P20._armFromMemory ? "p2p" : "file");
							GameBridge.Log(string.Concat(array5));
							if (P20._tempMode)
							{
								if (!TempSlot.SelectDone)
								{
									break;
								}
								if (!TempSlot.SelectOk)
								{
									TempSlot.RollbackSelect();
									P20._tempMode = false;
									P20._armed = false;
									P20._tempLeavePending = false;
									P20._injectLive = false;
									GameBridge.Log("temp_enter_abort reason=select via=" + TempSlot.SelectVia);
									try
									{
										EnterOverlay.ShowBanner("进入房主房间失败（切换存档位失败）");
									}
									catch
									{
									}
									P20._flow = P20.Flow.None;
									break;
								}
							}
							P20._flow = P20.Flow.MoveToRoomPush;
							P20._flowTries = 0;
							P20._flowNext = DateTime.MinValue;
							P20._flowDeadline = utcNow.AddSeconds(30.0);
						}
					}
					break;
				case P20.Flow.MoveToRoomPush:
					if (P20._enterTries == 0)
					{
						P20._enterStartAt = utcNow;
						P20._enterH0 = GameBridge.ActiveSceneHandle();
						P20._enterTries = 1;
						P20._enterConfirmAt = utcNow.AddSeconds(3.0);
						string text5;
						string text6;
						GameBridge.PushMoveToRoomRequest(out text5, out text6);
						GameBridge.Log("p26_enter push n=1 scene=" + GameBridge.ActiveSceneName());
					}
					else
					{
						bool flag6 = false;
						try
						{
							int num2;
							flag6 = GameBridge.IsSceneLoaded("S_RoomScene") || GameBridge.ActiveSceneHandle() != P20._enterH0 || GameBridge.CountInstallers(out num2) > 0;
						}
						catch
						{
						}
						int num16 = -1;
						int num17 = -1;
						int num18 = -1;
						try
						{
							num16 = GameBridge.CountLoadedRooms();
						}
						catch
						{
						}
						try
						{
							int num2;
							num17 = GameBridge.CountInstallers(out num2);
						}
						catch
						{
						}
						if (flag6)
						{
							try
							{
								string text6;
								num18 = GameBridge.PlacedRoomObjectCount(out text6);
							}
							catch
							{
							}
							if (num16 > 1)
							{
								bool flag7 = false;
								try
								{
									flag7 = GameBridge.IsActiveScene("S_RoomScene");
								}
								catch
								{
								}
								if (flag7)
								{
									int num19 = num16;
									P20.DrainExtraScenes();
									try
									{
										num16 = GameBridge.CountLoadedRooms();
									}
									catch
									{
									}
									try
									{
										int num2;
										num17 = GameBridge.CountInstallers(out num2);
									}
									catch
									{
									}
									GameBridge.Log("p26_enter predrain rooms_before=" + num19.ToString() + " rooms_after=" + num16.ToString());
								}
							}
							int num20 = -1;
							try
							{
								num20 = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName());
							}
							catch
							{
							}
							if (P20.EnterStable(num16, num17, num18, num20))
							{
								GuestSession.SetStable("enter");
								P20._entered = true;
								int num21 = -1;
								try
								{
									GameBridge.TryReadCurrentSelectUserRoomId(out num21);
								}
								catch
								{
								}
								GameBridge.Log("p26_enter_check select=" + num21.ToString() + " active=" + GameBridge.ActiveSceneName());
								if (P20._armSlot >= 0 && num21 >= 0 && num21 != P20._armSlot)
								{
									GameBridge.Log("p26_enter_mismatch expect=" + P20._armSlot.ToString() + " have=" + num21.ToString());
								}
								GameBridge.Log(string.Concat(new string[]
								{
									"p26_enter ok=1 scene=",
									GameBridge.ActiveSceneName(),
									" placed=",
									num18.ToString(),
									" expect=",
									P20._expectItems.ToString(),
									" expect_handlers=",
									P20._expectHandlers.ToString(),
									" rooms=1 inst=1 tries=",
									P20._enterTries.ToString()
								}));
								P20.DrainExtraScenes();
								if (!P20.EnsureSelectAfterEnter())
								{
									break;
								}
								P20._flow = P20.Flow.EditPush;
								P20._flowDeadline = utcNow.AddSeconds(60.0);
								break;
							}
							else if (utcNow >= P20._enterHoldLogAt)
							{
								P20._enterHoldLogAt = utcNow.AddSeconds(1.0);
								GameBridge.Log(string.Concat(new string[]
								{
									"p26_enter hold rooms=",
									num16.ToString(),
									" inst=",
									num17.ToString(),
									" placed=",
									num18.ToString(),
									" tries=",
									P20._enterTries.ToString(),
									" accepted=",
									GameBridge.LastPushAccepted.ToString()
								}));
							}
						}
						if (flag6 && (num16 <= 0 || num18 < 0))
						{
							if (utcNow >= P20._enterWaitLogAt)
							{
								P20._enterWaitLogAt = utcNow.AddMilliseconds(500.0);
								GameBridge.Log(string.Concat(new string[]
								{
									"p26_enter wait rooms=",
									num16.ToString(),
									" placed=",
									num18.ToString(),
									" inst=",
									num17.ToString(),
									" tries=",
									P20._enterTries.ToString()
								}));
							}
						}
						else if (!flag6 && GameBridge.LastPushAccepted <= 0 && utcNow >= P20._enterConfirmAt && P20._enterTries <= 3)
						{
							P20._enterTries++;
							P20._enterConfirmAt = utcNow.AddSeconds(3.0);
							P20._enterStartAt = utcNow;
							string text5;
							string text6;
							GameBridge.PushMoveToRoomRequest(out text6, out text5);
							GameBridge.Log("p26_repush n=" + P20._enterTries.ToString());
						}
						else if (P20._enterStartAt != DateTime.MinValue && GameBridge.LastPushAccepted <= 0 && (utcNow - P20._enterStartAt).TotalSeconds >= 20.0)
						{
							GameBridge.Log("p26_enter giveup reason=timeout tries=" + P20._enterTries.ToString() + " accepted=" + GameBridge.LastPushAccepted.ToString());
							P20.AbortEnter("enter_timeout");
							P20._flow = P20.Flow.None;
						}
					}
					break;
				case P20.Flow.EditPush:
					if (GameBridge.IsEditSceneLoaded() || P20._editPushed)
					{
						P20._flow = P20.Flow.None;
					}
					else if (utcNow >= P20._flowDeadline)
					{
						GameBridge.Log("p25_edit_push ok=0 reason=timeout");
						GameBridge.Log("edit_fail_soft=1 stage=flow");
						try
						{
							EnterOverlay.ShowToast("自动进入编辑失败，可手动点编辑");
						}
						catch
						{
						}
						P20._flow = P20.Flow.None;
					}
					break;
				case P20.Flow.ExitTitleWait:
				{
					double num22 = ((P20._flowAt == DateTime.MinValue) ? 0.0 : (utcNow - P20._flowAt).TotalSeconds);
					bool flag8 = false;
					try
					{
						flag8 = GameBridge.IsSceneLoaded("S_RoomScene");
					}
					catch
					{
					}
					if (flag8)
					{
						if (num22 >= 10.0)
						{
							GameBridge.Log("exit_scene_gone waited=10 timeout=1 scene=" + GameBridge.ActiveSceneName());
							GameBridge.Log("p26_exit_abort reason=room_still");
							P20.LogExitFinal();
							P20.P221TryFail(false, "exit_fail");
							P20._flow = P20.Flow.None;
						}
					}
					else
					{
						int num2;
						if (!P20._exitSceneGoneLogged)
						{
							P20._exitSceneGoneLogged = true;
							string text18 = "exit_scene_gone waited=";
							num2 = (int)Math.Max(0.0, num22);
							GameBridge.Log(text18 + num2.ToString());
						}
						string text19 = "exit_room_gone=1 waited=";
						num2 = (int)Math.Max(0.0, num22);
						GameBridge.Log(text19 + num2.ToString());
						bool flag9 = false;
						bool flag10 = false;
						bool flag11 = false;
						try
						{
							flag9 = GameBridge.IsActiveScene("S_HomeScene");
							flag10 = GameBridge.IsSceneLoaded("S_TitleScene");
							flag11 = GameBridge.IsActiveScene("S_TitleScene");
						}
						catch
						{
						}
						if (flag9)
						{
							GameBridge.Log("exit_home=1 scene=" + GameBridge.ActiveSceneName());
							P20._flow = P20.Flow.ExitOwnRoom;
							P20._flowTries = 0;
							P20._flowNext = DateTime.MinValue;
							P20._flowDeadline = utcNow.AddSeconds(30.0);
						}
						else if (flag10 || flag11)
						{
							GameBridge.Log("p26_exit_title reached=1 scene=" + GameBridge.ActiveSceneName());
							P20._flow = P20.Flow.ExitTitleNext;
							P20._flowTries = 0;
							P20._flowNext = DateTime.MinValue;
							P20._flowDeadline = utcNow.AddSeconds(15.0);
						}
						else if (utcNow >= P20._flowDeadline)
						{
							GameBridge.Log("p26_exit_title fail reason=timeout scene=" + GameBridge.ActiveSceneName());
							P20.LogExitFinal();
							P20.P221TryFail(false, "exit_fail");
							P20._flow = P20.Flow.None;
						}
					}
					break;
				}
				case P20.Flow.ExitTitleNext:
					if (GameBridge.IsActiveScene("S_HomeScene"))
					{
						GameBridge.Log("p26_exit_home via=title_next try=" + P20._flowTries.ToString());
						P20._flow = P20.Flow.ExitOwnRoom;
						P20._flowTries = 0;
						P20._flowNext = DateTime.MinValue;
						P20._flowDeadline = utcNow.AddSeconds(30.0);
					}
					else if (P20._flowTries < 50 && utcNow >= P20._flowNext)
					{
						P20._flowTries++;
						P20._flowNext = utcNow.AddMilliseconds(100.0);
						string text20;
						string text21;
						bool flag12 = GameBridge.PushTitleSequenceNext(out text20, out text21);
						string[] array6 = new string[9];
						array6[0] = "p26_exit_title_next n=";
						array6[1] = P20._flowTries.ToString();
						array6[2] = " ok=";
						int num23 = 3;
						int num2 = ((flag12) ? 1 : 0);
						array6[num23] = num2.ToString();
						array6[4] = " via=";
						array6[5] = text20 ?? "-";
						array6[6] = " scene=";
						array6[7] = GameBridge.ActiveSceneName();
						array6[8] = (string.IsNullOrEmpty(text21) ? "" : (" err=" + text21));
						GameBridge.Log(string.Concat(array6));
					}
					else if (P20._flowTries >= 50 || utcNow >= P20._flowDeadline)
					{
						GameBridge.Log("p26_exit_title_next fail reason=" + ((P20._flowTries >= 50) ? "tries" : "timeout"));
						P20.P221TryFail(false, "exit_fail");
						P20._flow = P20.Flow.None;
					}
					break;
				case P20.Flow.ExitOwnRoom:
					if (P20._exitPushN == 0)
					{
						int num24 = -1;
						try
						{
							num24 = GameBridge.CountLoadedRooms();
						}
						catch
						{
						}
						GameBridge.Log("exit_pre_enter rooms=" + num24.ToString());
						if (num24 > 0)
						{
							if (P20._exitPreSince == DateTime.MinValue)
							{
								P20._exitPreSince = utcNow;
							}
							if ((utcNow - P20._exitPreSince).TotalSeconds >= 12.0)
							{
								GameBridge.Log("p26_exit_abort reason=pre_rooms pre=" + num24.ToString());
								GameBridge.Log("exit_fail_soft=1 reason=pre_rooms");
								P20.LogExitFinal();
								P20.Disarm("exit_pre_rooms");
								P20.ClearExitResidue("exit_pre_rooms");
							}
						}
						else
						{
							P20._exitPreSince = DateTime.MinValue;
							P20._exitPushN = 1;
							P20._exitPushAt = utcNow;
							bool flag13 = false;
							int num25 = ((P20._origSelect >= 0) ? P20._origSelect : (-1));
							string text5;
							try
							{
								flag13 = GameBridge.SetSelectUserRoomIdDirect(num25, out text5);
							}
							catch
							{
							}
							int num26 = -1;
							try
							{
								GameBridge.TryReadCurrentSelectUserRoomId(out num26);
							}
							catch
							{
							}
							string[] array7 = new string[6];
							array7[0] = "exit_select=";
							array7[1] = num25.ToString();
							array7[2] = " ok=";
							int num27 = 3;
							int num2 = ((flag13) ? 1 : 0);
							array7[num27] = num2.ToString();
							array7[4] = " verify=";
							array7[5] = num26.ToString();
							GameBridge.Log(string.Concat(array7));
							string text6;
							GameBridge.PushMoveToRoomRequest(out text5, out text6);
							GameBridge.Log("exit_own_enter ok=0 pushed=1 placed=-1 handlers=-1");
						}
					}
					else
					{
						bool flag14 = false;
						try
						{
							flag14 = GameBridge.IsSceneLoaded("S_RoomScene");
						}
						catch
						{
						}
						int num28 = -1;
						try
						{
							num28 = GameBridge.CurrentRoomIdFromUrd();
						}
						catch
						{
						}
						int num29 = -1;
						try
						{
							string text6;
							num29 = (flag14 ? GameBridge.PlacedRoomObjectCount(out text6) : (-1));
						}
						catch
						{
						}
						int num30 = -1;
						try
						{
							num30 = (flag14 ? GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName()) : (-1));
						}
						catch
						{
						}
						int num31 = -1;
						try
						{
							num31 = GameBridge.CountLoadedRooms();
						}
						catch
						{
						}
						if (num31 > 1)
						{
							GameBridge.Log("exit_multi n=" + num31.ToString());
							try
							{
								EnterOverlay.ShowToast("场景异常，请重启游戏");
							}
							catch
							{
							}
						}
						int num32 = 7;
						int num33 = 11;
						try
						{
							P20.OwnExpect(out num32, out num33);
						}
						catch
						{
						}
						double exitElapsed = (P20._exitPushAt == DateTime.MinValue) ? 0.0 : (utcNow - P20._exitPushAt).TotalSeconds;
						bool ownPlacedOk = num29 >= 0 && (num32 < 0 || num29 >= num32);
						// d303: guest own room slot 1 is EMPTY (save dump: 0 items -> scene placed=0 handlers=4). The old
						// `num29 > 0` gate could never pass -> 12s p26_exit_own timeout -> exit_fail_soft -> dirty P20 edit
						// state -> next rejoin died. Accept placed>=0 once settled and matching the slot-save item count.
						if (flag14 && ownPlacedOk && num30 >= num29 + 4 && num31 == 1 && exitElapsed >= 0.8)
						{
							GameBridge.Log("exit_own_enter ok=1 placed=" + num29.ToString() + " handlers=" + num30.ToString());
							GameBridge.Log(string.Concat(new string[]
							{
								"p26_exit_own ok=1 placed=",
								num29.ToString(),
								" handlers=",
								num30.ToString(),
								" scene=",
								GameBridge.ActiveSceneName()
							}));
							if (num30 != num29 + 4)
							{
								GameBridge.Log("exit_handlers_skew placed=" + num29.ToString() + " handlers=" + num30.ToString());
							}
							try { SaveFileGuard.VerifySlots(); } catch { }
							P20.Disarm("own_room");
							P20.ClearExitResidue("own_room");
							try
							{
								P3Link.ClearGuest();
							}
							catch
							{
							}
							GuestSession.Clear(true, "own_room");
							GameBridge.Log("guest_session=0 reason=restored");
							GameBridge.Log("guest_session=0 urd_restored=1 placed=" + num32.ToString() + " handlers=" + num33.ToString());
							P20.LogExitFinal();
						}
						else
						{
							double totalSeconds2 = (utcNow - P20._exitPushAt).TotalSeconds;
							int num34 = -1;
							try
							{
								num34 = GameBridge.ActiveSceneHandle();
							}
							catch
							{
							}
							if (P20._exitH != -2147483648 && num34 != P20._exitH)
							{
								P20._exitHChanges++;
								if (P20._exitHChanges >= 2 && (utcNow - P20._exitHAt).TotalSeconds <= 5.0)
								{
									GameBridge.Log("exit_loop_abort=1");
									string text22 = "loop_abort handles=";
									string text23 = P20._exitHChanges.ToString();
									string text24 = " span=";
									int num2 = (int)(utcNow - P20._exitHAt).TotalSeconds;
									GameBridge.Log(text22 + text23 + text24 + num2.ToString());
									P20.PushLocked = true;
									try
									{
										EnterOverlay.ShowToast("检测到重复加载，请重启游戏");
									}
									catch
									{
									}
								}
							}
							if (P20._exitH == -2147483648)
							{
								P20._exitH = num34;
								P20._exitHAt = utcNow;
							}
							else
							{
								P20._exitH = num34;
							}
							if (totalSeconds2 >= 12.0)
							{
								GameBridge.Log(string.Concat(new string[]
								{
									"p26_exit_own fail reason=timeout n=",
									P20._exitPushN.ToString(),
									" placed=",
									num29.ToString(),
									" handlers=",
									num30.ToString(),
									" rid=",
									num28.ToString()
								}));
								P20.LogExitFinal();
								GameBridge.Log("exit_fail_soft=1 reason=timeout");
								P20.Disarm("exit_timeout");
								P20.ClearExitResidue("exit_timeout");
							}
						}
					}
					break;
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("p26_flow fail=" + ex.GetType().Name);
				bool flag15 = P20._flow == P20.Flow.ExitTitleWait || P20._flow == P20.Flow.ExitTitleNext || P20._flow == P20.Flow.ExitOwnRoom || P20._flow == P20.Flow.ExitHomeWait;
				P20.P221TryFail(!flag15, flag15 ? "exit_fail" : "enter_fail");
				P20._flow = P20.Flow.None;
			}
		}

		// Token: 0x06000345 RID: 837 RVA: 0x0004C7E4 File Offset: 0x0004A9E4
		public static void Tick()
		{
			try
			{
				// d310: wait for an in-flight ExitFlow (edit_left_autoclose -> ExitFlow("edit_closed") -> ExitHomeWait/
				// ExitOwnRoom) to finish first. Resetting while _flow != None wiped _flow mid-exit -> the own-room
				// wait never ran and SessionGate stayed Exiting until watchdog exit_timeout (12s, d309 07:13:58).
				// ExitOwnRoom success/timeout always calls Disarm/ClearExitResidue which sets _flow = None.
				if (P20._resetWhenDisarmedWhy != null && !P20._armed && P20._flow == P20.Flow.None)
				{
					string rw = P20._resetWhenDisarmedWhy;
					P20._resetWhenDisarmedWhy = null;
					P20.ResetRuntimeState(rw);
				}
			}
			catch
			{
			}
			try
			{
				TempSlot.Tick();
			}
			catch
			{
			}
			if (P20._tempMode && !P20._leaving)
			{
				bool flag = false;
				try
				{
					flag = GameBridge.IsActiveScene("S_RoomScene") || GameBridge.IsSceneLoaded("S_RoomScene");
				}
				catch
				{
				}
				int num = -1;
				try
				{
					GameBridge.TryReadCurrentSelectUserRoomId(out num);
				}
				catch
				{
				}
				if (num > 0)
				{
					bool flag2 = num == P20._armSlot;
				}
				if (flag && P20._tempRoomSeen)
				{
					P20._tempGoneFrames = 0;
				}
				if (!flag && P20._tempRoomSeen && !(P20._tempPhase == "in_room") && !(P20._tempPhase == "leave") && DateTime.UtcNow >= P20._unblockLogAt)
				{
					P20._unblockLogAt = DateTime.UtcNow.AddSeconds(5.0);
					GameBridge.Log("temp_cleanup defer phase=" + P20._tempPhase);
				}
				if (flag && !P20._tempRoomSeen)
				{
					int num2 = -1;
					try
					{
						num2 = GameBridge.CurrentRoomIdFromUrd();
					}
					catch
					{
					}
					bool flag3 = false;
					try
					{
						flag3 = GameBridge.IsActiveScene("S_RoomScene");
					}
					catch
					{
					}
					if (num2 > 0 && num2 == P20._armSlot && flag3)
					{
						GameBridge.Log("temp_enter_detected via=urd roomId=" + num2.ToString());
						P20._tempRoomSeen = true;
						P20._tempPhase = "in_room";
						P20._tempGoneFrames = 0;
					}
				}
				else if (!flag && P20._tempRoomSeen && (P20._tempPhase == "in_room" || P20._tempPhase == "leave"))
				{
					P20._tempGoneFrames++;
					if (P20._tempGoneFrames >= 2)
					{
						P20._tempGoneFrames = 0;
						GameBridge.Log("temp_slot exit why=scene_gone room_seen=1 sel=" + num.ToString());
						P20._tempPhase = "leave";
						TempSlot.Cleanup("scene_gone");
						P20._tempMode = false;
						P20._tempLeavePending = false;
						P20._tempRoomSeen = false;
						P20._armed = false;
						P20._injectLive = false;
						P20._armSlot = -1;
						P20._armRoomId = -1;
					}
				}
			}
			if (P20._tempMode && P20._tempLeavePending)
			{
				bool flag4 = false;
				try
				{
					flag4 = GameBridge.IsActiveScene("S_RoomScene") || GameBridge.IsSceneLoaded("S_RoomScene");
				}
				catch
				{
				}
				if (!flag4)
				{
					TempSlot.Cleanup("leave");
					P20._tempMode = false;
					P20._tempLeavePending = false;
					P20._armed = false;
					P20._injectLive = false;
					P20._armSlot = -1;
					P20._armRoomId = -1;
				}
			}
			if (P20._restorePending)
			{
				double num3 = ((P20._restorePendingAt == DateTime.MinValue) ? 0.0 : (DateTime.UtcNow - P20._restorePendingAt).TotalSeconds);
				if (!P20.RoomBusy || num3 >= 5.0)
				{
					P20._restorePending = false;
					if (P20.RoomBusy)
					{
						P20._restoreBypass = true;
						try
						{
							P20.Restore(P20._restoreWhy, P20._restoreKeep);
						}
						catch
						{
						}
						finally
						{
							P20._restoreBypass = false;
						}
						GameBridge.Log("restore_force=timeout scene=" + GameBridge.ActiveSceneName());
					}
					else
					{
						try
						{
							P20.Restore(P20._restoreWhy, P20._restoreKeep);
						}
						catch
						{
						}
					}
				}
			}
			if (!P20._tempMode && TempSlot.HoldSave)
			{
				bool flag5 = false;
				try
				{
					flag5 = GameBridge.IsActiveScene("S_RoomScene") || GameBridge.IsSceneLoaded("S_RoomScene");
				}
				catch
				{
				}
				if (flag5)
				{
					P20._tempAbortGoneFrames = 0;
				}
				else
				{
					P20._tempAbortGoneFrames++;
					if (P20._tempAbortGoneFrames >= 2)
					{
						P20._tempAbortGoneFrames = 0;
						TempSlot.Cleanup("abort_gone");
						GameBridge.Log("temp_slot exit why=abort_gone");
					}
				}
			}
			if (P20._tempMode && !P20._leaving && P20._tempRoute == "auto_list")
			{
				DateTime utcNow = DateTime.UtcNow;
				bool flag6 = false;
				try
				{
					flag6 = GameBridge.IsSceneLoaded("S_SelectRoomSlotScene") || GameBridge.IsActiveScene("S_SelectRoomSlotScene");
				}
				catch
				{
				}
				if (flag6 && !P20._autoListClicked)
				{
					P20._autoListClicked = true;
					bool flag7 = false;
					try
					{
						string text;
						string text2;
						string text3;
						flag7 = GameBridge.PickSlotCellX(27, out text, out text2, out text3);
					}
					catch
					{
					}
					if (!flag7)
					{
						GameBridge.Log("slotsui_fail reason=card_missing slot=27");
					}
					P20._autoListAt = DateTime.UtcNow.AddSeconds(15.0);
				}
				else if (!flag6 && utcNow >= P20._autoListAt)
				{
					GameBridge.Log("slotsui_fail reason=open");
					P20._autoListAt = utcNow.AddSeconds(5.0);
				}
				else if (P20._autoListClicked && utcNow >= P20._autoListAt)
				{
					GameBridge.Log("slotsui_fail reason=timeout");
					P20._autoListAt = utcNow.AddSeconds(10.0);
				}
			}
			if (P20._tempMode && !P20._leaving && (P20._tempRoute == "start" || P20._tempRoute == "close_edit" || P20._tempRoute == "unload" || P20._tempRoute == "reset" || P20._tempRoute == "wait_home"))
			{
				DateTime utcNow2 = DateTime.UtcNow;
				bool flag8 = false;
				bool flag9 = false;
				bool flag10 = false;
				bool flag11 = false;
				try
				{
					flag8 = GameBridge.IsActiveScene("S_RoomScene");
					flag9 = GameBridge.IsSceneLoaded("S_RoomScene");
					flag10 = GameBridge.IsActiveScene("S_HomeScene");
					flag11 = GameBridge.IsEditSceneLoaded();
				}
				catch
				{
				}
				if (P20._tempRoute == "start")
				{
					if (flag11)
					{
						bool flag12 = false;
						try
						{
							string text2;
							string text3;
							flag12 = GameBridge.PushCloseRoomEditRequest(out text3, out text2);
						}
						catch
						{
						}
						string text4 = "temp_unload close_edit=";
						int num4 = ((flag12) ? 1 : 0);
						GameBridge.Log(text4 + num4.ToString());
						P20._tempRoute = "close_edit";
						P20._tempUnloadAt = utcNow2.AddSeconds(10.0);
					}
					else
					{
						P20._tempRoute = "unload";
						P20._tempUnloadAt = utcNow2.AddSeconds(10.0);
					}
				}
				else
				{
					if (P20._tempRoute == "close_edit")
					{
						if (!flag11)
						{
							P20._tempRoute = "unload";
							P20._tempUnloadAt = utcNow2.AddSeconds(10.0);
							goto IL_07ED;
						}
						if (!(utcNow2 >= P20._tempUnloadAt))
						{
							goto IL_07ED;
						}
						TempSlot.AbortEnter("unload");
						P20._tempMode = false;
						P20._armed = false;
						P20._tempRoute = "none";
						P20._tempPhase = "none";
						P20._flow = P20.Flow.None;
						try
						{
							EnterOverlay.ShowBanner("进入房主房间失败（退出编辑超时）");
							goto IL_07ED;
						}
						catch
						{
							goto IL_07ED;
						}
					}
					if (P20._tempRoute == "unload")
					{
						int num5 = 0;
						string text5 = null;
						try
						{
							string text2;
							num5 = GameBridge.UnloadRoomSceneHandlers(out text2, out text5);
						}
						catch
						{
						}
						if (num5 <= 0)
						{
							GameBridge.Log("temp_unload fail reason=no_handler err=" + (text5 ?? "-"));
							TempSlot.AbortEnter("unload");
							P20._tempMode = false;
							P20._armed = false;
							P20._tempRoute = "none";
							P20._tempPhase = "none";
							P20._flow = P20.Flow.None;
							P20._injectLive = false;
							try
							{
								EnterOverlay.ShowBanner("进入房主房间失败（清理旧房失败）");
							}
							catch
							{
							}
							return;
						}
						GameBridge.Log("reset_room skip reason=x2_forbidden");
						P20.AbortEnter("x2_forbidden");
						return;
					}
					else if (P20._tempRoute == "reset")
					{
						if (flag10 && !flag8 && !flag9)
						{
							if (P20._armSlot != 27 || P20._armRoomId != 27)
							{
								P20._armSlot = 27;
								P20._armRoomId = 27;
								GameBridge.Log("temp_arm_assert slot=27");
							}
							P20._tempRoute = "home";
							P20._tempPhase = "home";
							P20._flow = P20.Flow.MoveToRoomPush;
							P20._flowTries = 0;
							P20._flowNext = DateTime.MinValue;
							P20._flowDeadline = utcNow2.AddSeconds(30.0);
							GameBridge.Log("temp_route stage=home enter=1 scene=" + GameBridge.ActiveSceneName());
						}
						else if (utcNow2 >= P20._tempUnloadAt)
						{
							TempSlot.AbortEnter("reset");
							P20._tempMode = false;
							P20._armed = false;
							P20._tempRoute = "none";
							P20._tempPhase = "none";
							P20._flow = P20.Flow.None;
							try
							{
								EnterOverlay.ShowBanner("进入房主房间失败（返回大厅超时）");
							}
							catch
							{
							}
						}
					}
				}
			}
			IL_07ED:
			if (P20._tempMode && !P20._leaving)
			{
				if (!P20._tempRoomSeen && !P20._tempListMissingLogged && P20._tempCreateAt != DateTime.MinValue && (DateTime.UtcNow - P20._tempCreateAt).TotalSeconds >= 60.0)
				{
					P20._tempListMissingLogged = true;
					if (P20._armSlot == 27)
					{
						GameBridge.Log("temp_slot list_missing slot=27");
					}
					else
					{
						GameBridge.Log("temp_slot list_missing slot=" + P20._armSlot.ToString());
					}
					string text6 = "temp_slot list_missing getslots_calls=";
					int num4 = TempSlot.GetSlotsCalls;
					GameBridge.Log(text6 + num4.ToString());
					GameBridge.Log("temp_slot not_entered slot=" + P20._armSlot.ToString());
					try
					{
						EnterOverlay.ShowBanner("该版本不支持额外房间，需换方案");
					}
					catch
					{
					}
				}
				if (P20._tempRoomSeen && !P20._tempWrongLogged)
				{
					P20._tempWrongLogged = true;
					int num6 = -1;
					try
					{
						num6 = GameBridge.CurrentRoomIdFromUrd();
					}
					catch
					{
					}
					if (num6 > 0 && num6 != P20._armSlot)
					{
						GameBridge.Log("temp_enter_wrong roomId=" + num6.ToString() + " expect=" + P20._armSlot.ToString());
						try
						{
							EnterOverlay.ShowBanner("进入的不是临时房间，请重新选择");
						}
						catch
						{
						}
					}
				}
			}
			try
			{
				if (RoomPreviewMod.WatchdogActive)
				{
					var swTick = System.Diagnostics.Stopwatch.StartNew();
					FurnitureSync.Tick();
					swTick.Stop();
					FurnitureSync.NoteTickMs(swTick.Elapsed.TotalMilliseconds);
				}
			}
			catch
			{
			}
			try
			{
				P20.UiProbeTick();
			}
			catch
			{
			}
			try
			{
				P20.UnloadV2Tick();
			}
			catch
			{
			}
			try
			{
				P20.LateEnterTick();
			}
			catch
			{
			}
			try
			{
				P20.AbortTick();
			}
			catch
			{
			}
			try
			{
				P20.AutoEditTick();
			}
			catch
			{
			}
			try
			{
				P20.InjectReenterTick();
			}
			catch
			{
			}
			try
			{
				P20.OwnReturnTick();
			}
			catch
			{
			}
			try
			{
				P20.DialogProbeTick();
			}
			catch
			{
			}
			try
			{
				P20.V2Tick();
			}
			catch
			{
			}
			P20.FlowTick();
			P20.OverlayTick();
			if (P20._urdPending && !P20._urdHold && GameBridge.IsActiveScene("S_RoomScene"))
			{
				DateTime utcNow3 = DateTime.UtcNow;
				if (utcNow3 >= P20._urdTryAt)
				{
					P20._urdTryAt = utcNow3.AddSeconds(2.0);
					bool flag13 = false;
					string text7 = null;
					try
					{
						flag13 = P20.RestoreUrd(out text7);
					}
					catch
					{
					}
					P20._urdRestored = flag13;
					P20._urdPending = !flag13;
					int num4;
					if (!flag13)
					{
						P20._urdTries++;
						if (P20._urdTries >= 10)
						{
							P20._urdHold = true;
							string[] array = new string[6];
							array[0] = "save_block_hold reason=urd tries=";
							array[1] = P20._urdTries.ToString();
							array[2] = " expect=";
							array[3] = P20._urdExpect.ToString();
							array[4] = " have=";
							int num7 = 5;
							num4 = P20.CurrentItemsNow();
							array[num7] = num4.ToString();
							GameBridge.Log(string.Concat(array));
						}
					}
					string[] array2 = new string[12];
					array2[0] = "p20_restore_urd ok=";
					int num8 = 1;
					num4 = ((flag13) ? 1 : 0);
					array2[num8] = num4.ToString();
					array2[2] = " expect_items=";
					int num9 = 3;
					num4 = ((P20._urdExpect >= 0) ? P20._urdExpect : P20._origCurItems);
					array2[num9] = num4.ToString();
					array2[4] = " have_items=";
					int num10 = 5;
					num4 = P20.CurrentItemsNow();
					array2[num10] = num4.ToString();
					array2[6] = " pending=";
					int num11 = 7;
					num4 = ((P20._urdPending) ? 1 : 0);
					array2[num11] = num4.ToString();
					array2[8] = " try=";
					array2[9] = P20._urdTries.ToString();
					array2[10] = " late=1 err=";
					array2[11] = text7 ?? "-";
					GameBridge.Log(string.Concat(array2));
				}
			}
			if (!P20._urdRestored && P20._urdReloadPushed && P20._urdExpect >= 0 && DateTime.UtcNow >= P20._urdVerifyAt)
			{
				P20._urdVerifyAt = DateTime.UtcNow.AddSeconds(1.0);
				int num12 = P20.CurrentItemsNow();
				if (num12 == P20._urdExpect)
				{
					P20._urdRestored = true;
					P20._urdPending = false;
					P20._urdHold = false;
					GameBridge.Log("restore_urd_reload verify=1 expect=" + P20._urdExpect.ToString() + " have=" + num12.ToString());
				}
			}
			P20.TryUnblockSave();
			if (P20._leaving)
			{
				P20.LeaveTick();
				return;
			}
			if (!P20._armed)
			{
				return;
			}
			try
			{
				bool flag14 = GameBridge.IsActiveScene("S_RoomScene");
				bool flag15 = GameBridge.IsEditSceneLoaded();
				bool flag16 = GameBridge.IsSceneLoaded("S_DialogScene");
				if (flag15 && P20._flow == P20.Flow.None && P20._eaStopped && !P20._leaving)
				{
					// d285x: once the edit scene is up and the V2 session owns it, the legacy enter-gate
					// counters (PlacedRoomObjectCount + RoomProbe.CountHandlers full all-objects scan every
					// 500ms) and progress logs are dead weight. Keep only the edit-close detection state.
					P20._editSeen = true;
					P20._editGoneFrames = 0;
					P20._dlgPrev = flag16;
					return;
				}
				string text3;
				int num13 = (flag14 ? GameBridge.PlacedRoomObjectCount(out text3) : (-1));
				int num14 = (flag14 ? RoomProbe.CountHandlers() : (-1));
				bool flag17 = num13 != P20._lastPlaced;
				bool flag18 = num13 >= 0 && num13 == P20._lastPlaced;
				bool flag19 = flag14 && P20._expectItems >= 0 && num13 >= P20._expectItems;
				if (num13 != P20._lastPlaced)
				{
				}
				if (P20._expectItems >= 0 && num13 < P20._expectItems)
				{
					P20._loadIgnoreSince = DateTime.MinValue;
					P20._loadIgnored = false;
				}
				P20._lastPlaced = num13;
				if (flag19 && flag18)
				{
					if (P20._roomStableAt == DateTime.MinValue)
					{
						P20._roomStableAt = DateTime.UtcNow;
					}
				}
				else
				{
					P20._roomStableAt = DateTime.MinValue;
				}
				DateTime utcNow4 = DateTime.UtcNow;
				bool flag20 = flag19 && P20._roomStableAt != DateTime.MinValue && (utcNow4 - P20._roomStableAt).TotalSeconds >= 3.0;
				if ((flag17 || flag20 != P20._lastReady) && P20._flow == P20.Flow.EditPush)
				{
					P20._flowDeadline = DateTime.UtcNow.AddSeconds(60.0);
				}
				P20._lastReady = flag20;
				if (!flag20 && flag19 && flag18 && P20._roomStableAt != DateTime.MinValue && (utcNow4 - P20._roomStableAt).TotalSeconds >= 8.0 && P20.RoomLoading(out text3))
				{
					flag20 = true;
					if (utcNow4 >= P20._readyForceAt)
					{
						P20._readyForceAt = utcNow4.AddSeconds(5.0);
						GameBridge.Log("p20_ready_force loading=1 placed=" + num13.ToString() + " expect=" + P20._expectItems.ToString());
					}
				}
				if (!P20._idsLogged && flag14 && P20._expectItems > 0 && num13 > 0)
				{
					P20._idsLogged = true;
					P20.LogIds(num13);
				}
				if (flag14 || flag15)
				{
					try
					{
						GameBridge.DumpByScene("RoomSceneInstaller", "installer");
					}
					catch
					{
					}
					try
					{
						GameBridge.DumpByScene("RoomItemObjectHandler", "handlers");
					}
					catch
					{
					}
				}
				if (!P20._handlersLogDone && flag14 && P20._expectItems > 0)
				{
					P20._handlersLogDone = true;
					GameBridge.Log(string.Concat(new string[]
					{
						"p20_handlers src=live placed=",
						num13.ToString(),
						" handlers=",
						num14.ToString(),
						" expect=",
						P20._expectItems.ToString()
					}));
				}
				if (P20._tempMode && flag14 && P20._expectItems > 0 && (num13 > P20._expectItems || (P20._placedPrev >= 0 && num13 < P20._placedPrev && num13 != P20._expectItems)) && DateTime.UtcNow >= P20._overlapLogAt)
				{
					P20._overlapLogAt = DateTime.UtcNow.AddSeconds(1.0);
					GameBridge.Log(string.Concat(new string[]
					{
						"temp_overlap_detected old=",
						P20._placedPrev.ToString(),
						" new=",
						num13.ToString(),
						" expect=",
						P20._expectItems.ToString()
					}));
					if (!P20._tempHandlerUnloadTried)
					{
						P20._tempHandlerUnloadTried = true;
						int num17 = 0;
						try
						{
							string text;
							num17 = GameBridge.UnloadRoomSceneHandlers(out text3, out text);
						}
						catch
						{
						}
						string text9 = "temp_handler_unload ok=";
						int num4 = ((num17 > 0) ? 1 : 0);
						GameBridge.Log(text9 + num4.ToString() + " n=" + num17.ToString());
					}
				}
				if (flag14 && flag20 && P20._placedPrev >= 0 && num13 < P20._placedPrev && utcNow4 >= P20._overlapLogAt)
				{
					P20._overlapLogAt = utcNow4.AddSeconds(1.0);
					GameBridge.Log("p20_overlap_detect old=" + P20._placedPrev.ToString() + " new=" + num13.ToString());
				}
				if (num13 >= 0)
				{
					P20._placedPrev = num13;
				}
				if (!P20._subDeleteDone && flag14 && P20._armSlot >= 0 && !GuestSession.Guest && (!P20._tempMode || P20._tempPhase == "in_room") && DateTime.UtcNow >= P20._subDeleteAt)
				{
					int num18 = -1;
					try
					{
						num18 = GameBridge.CurrentRoomIdFromUrd();
					}
					catch
					{
					}
					bool flag23 = false;
					try
					{
						flag23 = GameBridge.IsActiveScene("S_RoomScene");
					}
					catch
					{
					}
					if (flag23 && num18 == P20._armSlot)
					{
						P20._subDeleteAt = DateTime.UtcNow.AddSeconds(2.0);
						bool flag24 = false;
						if (GuestSession.Guest && !P20._leaving)
						{
							P20._subDeleteDone = true;
							GameBridge.Log("subavatar_delete skip reason=main_path");
							return;
						}
						try
						{
							string text;
							flag24 = GameBridge.PushDeleteAllSubAvatars(out text, out text3);
						}
						catch
						{
						}
						P20._subDeleteTry++;
						if (flag24 || P20._subDeleteTry >= 2)
						{
							P20._subDeleteDone = true;
							if (!flag24)
							{
								GameBridge.Log("subavatar_delete fail try=" + P20._subDeleteTry.ToString());
							}
						}
					}
				}
				if (flag14 && !P20._roomSeen)
				{
					if (P20._moveNoop)
					{
						int num19 = -1;
						try
						{
							GameBridge.TryReadCurrentSelectUserRoomId(out num19);
						}
						catch
						{
						}
						if (num19 >= 0 && P20._armRoomId >= 0 && num19 != P20._armRoomId)
						{
							GameBridge.Log("p26_enter_contradiction expect=" + P20._armRoomId.ToString() + " have=" + num19.ToString());
							try
							{
								EnterOverlay.ShowToast("进入结果异常，请重试");
							}
							catch
							{
							}
						}
						P20._moveNoop = false;
					}
					P20._roomSeen = true;
					P20._roomAt = DateTime.UtcNow;
					P20._roomSeenAt = DateTime.UtcNow;
					int num20 = -1;
					try
					{
						GameBridge.TryReadCurrentSelectUserRoomId(out num20);
					}
					catch
					{
					}
					if (P20._armRoomId >= 0 && num20 >= 0 && num20 != P20._armRoomId)
					{
						GameBridge.Log("p20_room_mismatch expect=" + P20._armRoomId.ToString() + " have=" + num20.ToString());
						try
						{
							EnterOverlay.ShowToast("房间不一致，请重试");
						}
						catch
						{
						}
					}
				}
				if (flag20 && !P20._loadedLogged)
				{
					P20._loadedLogged = true;
					int num21 = -1;
					try
					{
						GameBridge.TryReadCurrentSelectUserRoomId(out num21);
					}
					catch
					{
					}
					GameBridge.Log(string.Concat(new string[]
					{
						"p20_loaded select=",
						num21.ToString(),
						" active=",
						GameBridge.ActiveSceneName(),
						" armRoom=",
						P20._armRoomId.ToString(),
						" scene=true placed=",
						num13.ToString(),
						" handlers=",
						num14.ToString(),
						" expected=",
						P20._expectItems.ToString(),
						" push=0 push_reason=",
						P20._pushReason()
					}));
					if (num13 == P20._expectItems && P20._expectItems >= 0)
					{
						P20.TriggerEditAuto("p20_loaded");
					}
				}
				else if (!flag14 && !flag15 && P20._roomSeen)
				{
					P20._roomSeen = false;
					P20._loadedLogged = false;
					if (P20._p221Stage == "loading" || P20._p221Stage == "ready" || P20._p221Stage == "entering" || (P20._p221EnterSide && P20._flow > P20.Flow.None))
					{
						GameBridge.Log("p20_home_skip stage=" + P20._p221Stage + " flow=" + P20._flow.ToString());
						return;
					}
					GameBridge.Log("p20_home scene=" + GameBridge.ActiveSceneName());
					P20.Restore("home");
					return;
				}
				if (P20._armed && !P20._watchdogFired && !P20._editSeen && P20._flow == P20.Flow.None && !P20._exitDone && P20._armedAt != DateTime.MinValue)
				{
					bool flag25 = P20._roomStableAt != DateTime.MinValue && (DateTime.UtcNow - P20._roomStableAt).TotalSeconds >= 2.0;
					if (flag14 && flag20 && flag25 && !P20._editPushed)
					{
						P20._armedAt = DateTime.UtcNow;
					}
					else if ((DateTime.UtcNow - P20._armedAt).TotalSeconds >= 90.0)
					{
						P20._watchdogFired = true;
						ConfigHook.Suspended = true;
						string[] array3 = new string[8];
						array3[0] = "p20_watchdog timeout=90 gate=0 scene=";
						array3[1] = GameBridge.ActiveSceneName();
						array3[2] = " buttons=";
						int num22 = 3;
						int num4 = GameBridge.CountRoomButtons();
						array3[num22] = num4.ToString();
						array3[4] = " placed=";
						array3[5] = num13.ToString();
						array3[6] = " handlers=";
						array3[7] = num14.ToString();
						GameBridge.Log(string.Concat(array3));
						P20.Restore("watchdog", true);
						string text10;
						string text11;
						bool flag26 = GameBridge.PushMoveToTitleRequest(out text10, out text11);
						string[] array4 = new string[6];
						array4[0] = "p26_exit_title push=";
						int num23 = 1;
						num4 = ((flag26) ? 1 : 0);
						array4[num23] = num4.ToString();
						array4[2] = " via=";
						array4[3] = text10 ?? "-";
						array4[4] = " why=watchdog";
						array4[5] = (string.IsNullOrEmpty(text11) ? "" : (" err=" + text11));
						GameBridge.Log(string.Concat(array4));
						P20._flow = P20.Flow.ExitTitleWait;
						P20._flowAt = DateTime.UtcNow;
						P20._flowDeadline = DateTime.UtcNow.AddSeconds(90.0);
						P20._flowTries = 0;
						P20._flowNext = DateTime.MinValue;
						return;
					}
				}
				if (!flag15 && flag14 && P20._expectItems > 0)
				{
					int num24 = 0;
					try
					{
						num24 = P20.CountCanvases(null);
					}
					catch
					{
					}
					if (num24 > 0)
					{
					}
				}
				if (P20._uiCloseAt != DateTime.MinValue && (P20._editPushed || flag15))
				{
					P20._uiCloseAt = DateTime.MinValue;
					P20._uiCloseChecked = true;
					P20._uiCloseN = 0;
					string[] array5 = new string[10];
					array5[0] = "p20_ui_close skip=edit checked=";
					int num25 = 1;
					int num4 = ((P20._uiCloseChecked) ? 1 : 0);
					array5[num25] = num4.ToString();
					array5[2] = " n=";
					array5[3] = P20._uiCloseN.ToString();
					array5[4] = " extra=";
					int num26 = 5;
					num4 = ((P20._uiExtraSeen) ? 1 : 0);
					array5[num26] = num4.ToString();
					array5[6] = " hide=";
					int num27 = 7;
					num4 = ((P20._uiForceHidden) ? 1 : 0);
					array5[num27] = num4.ToString();
					array5[8] = " auto=";
					int num28 = 9;
					num4 = 0;
					array5[num28] = num4.ToString();
					GameBridge.Log(string.Concat(array5));
				}
				if (P20._stallShown && (flag15 || P20._editPushed))
				{
					P20._stallShown = false;
					P20._stallKind = null;
					try
					{
						EnterOverlay.Hide();
					}
					catch
					{
					}
					GameBridge.Log("stall_autoclose=1");
				}
				if (flag15 && !P20._editPushed)
				{
					P20._editPushed = true;
					if (P20._tempMode)
					{
						GameBridge.Log("temp_edit_manual=1 scene=" + GameBridge.ActiveSceneName());
					}
					GameBridge.Log("ui_forcehide=off sel_clear=off auto_edit=off");
					if (!P20._panelClosed)
					{
						P20._panelClosed = true;
						try
						{
							/* legacy panel removed */
						}
						catch
						{
						}
					}
					try
					{
						EnterOverlay.Hide();
					}
					catch
					{
					}
					GameBridge.Log("p20_edit_push ok=1 via=scene pushes=0 clicks=0");
					P20.LogUiDump();
					P20._uiCloseAt = DateTime.UtcNow.AddSeconds(1.0);
					P20._uiCloseN = 0;
					P20._uiCloseChecked = false;
					P20._uiExtraSeen = false;
					P20.LogIds(num13);
				}
				if (!P20._browseOnly && !P20._leaving && flag14 && !P20._editPushed && !P20._stallShown && !flag15)
				{
					DateTime utcNow5 = DateTime.UtcNow;
					if (P20._slowPlaced != num13)
					{
						P20._slowPlaced = num13;
						P20._placedChangeAt = utcNow5;
					}
					if (P20._stallHandlers != num14)
					{
						P20._stallHandlers = num14;
						P20._handlersChangeAt = utcNow5;
					}
					string text14;
					bool flag27 = P20.RoomLoading(out text14);
					bool flag28 = (P20._placedChangeAt != DateTime.MinValue && (utcNow5 - P20._placedChangeAt).TotalSeconds < 10.0) || (P20._handlersChangeAt != DateTime.MinValue && (utcNow5 - P20._handlersChangeAt).TotalSeconds < 10.0);
					bool flag29 = P20._roomSeenAt == DateTime.MinValue || (utcNow5 - P20._roomSeenAt).TotalSeconds < 30.0;
					bool flag30 = P20._expectItems >= 0 && num13 == P20._expectItems && P20._expectHandlers > 0 && num14 >= P20._expectHandlers;
					if (flag30)
					{
						P20._slowSince = utcNow5;
						P20._stallSince = utcNow5;
						P20._stallLoadSince = DateTime.MinValue;
						P20._noHandlerSince = DateTime.MinValue;
						if (utcNow5 >= P20._stallSkipLogAt)
						{
							P20._stallSkipLogAt = utcNow5.AddSeconds(5.0);
							GameBridge.Log(string.Concat(new string[]
							{
								"stall_skip reason=ready placed=",
								num13.ToString(),
								" handlers=",
								num14.ToString(),
								" expect=",
								P20._expectItems.ToString()
							}));
						}
					}
					else if (flag28 || flag29)
					{
						P20._slowSince = utcNow5;
						P20._stallSince = utcNow5;
						P20._stallLoadSince = (flag27 ? utcNow5 : DateTime.MinValue);
					}
					else
					{
						if (flag27)
						{
							if (P20._stallLoadSince == DateTime.MinValue)
							{
								P20._stallLoadSince = utcNow5;
							}
						}
						else
						{
							P20._stallLoadSince = DateTime.MinValue;
						}
						bool flag31 = flag27 && P20._stallLoadSince != DateTime.MinValue && (utcNow5 - P20._stallLoadSince).TotalSeconds >= 60.0;
						bool flag32 = !flag27 && P20._expectItems > 0 && num13 >= 0 && num13 < P20._expectItems && (utcNow5 - P20._slowSince).TotalSeconds >= 30.0;
						bool flag33 = !flag27 && P20._expectItems > 0 && num13 >= P20._expectItems && P20._stallSince != DateTime.MinValue && (utcNow5 - P20._stallSince).TotalSeconds >= 40.0;
						bool flag34 = P20._expectItems > 0 && num13 >= P20._expectItems && num14 >= 0 && num14 <= 1;
						if (flag34)
						{
							if (P20._noHandlerSince == DateTime.MinValue)
							{
								P20._noHandlerSince = utcNow5;
							}
						}
						else
						{
							P20._noHandlerSince = DateTime.MinValue;
						}
						bool flag35 = flag34 && P20._noHandlerSince != DateTime.MinValue && (utcNow5 - P20._noHandlerSince).TotalSeconds >= 30.0;
						if (!flag30 && !P20._slowBannerShown && P20._roomSeenAt != DateTime.MinValue && (utcNow5 - P20._roomSeenAt).TotalSeconds >= 20.0 && !flag31)
						{
							P20._slowBannerShown = true;
							try
							{
								EnterOverlay.ShowToast("房间加载较慢，可继续等待");
							}
							catch
							{
							}
						}
						if (!flag30 && (flag31 || flag32 || flag33 || flag35))
						{
							P20._stallShown = true;
							P20._stallCount++;
							string text15 = (flag31 ? "stuck" : (flag35 ? "no_handlers" : (flag33 ? "hand_stall" : "slow")));
							string[] array6 = new string[15];
							array6[0] = "p20_load_stall kind=";
							array6[1] = text15;
							array6[2] = " placed=";
							array6[3] = num13.ToString();
							array6[4] = " handlers=";
							array6[5] = num14.ToString();
							array6[6] = " expect=";
							array6[7] = P20._expectItems.ToString();
							array6[8] = " loading=";
							int num29 = 9;
							int num4 = ((flag27) ? 1 : 0);
							array6[num29] = num4.ToString();
							array6[10] = " why=";
							array6[11] = text14 ?? "-";
							array6[12] = " elapsed=";
							int num30 = 13;
							num4 = (int)(utcNow5 - P20._slowSince).TotalSeconds;
							array6[num30] = num4.ToString();
							int num31 = 14;
							string text16;
							if (!flag35)
							{
								text16 = "";
							}
							else
							{
								string text17 = " nohand=";
								num4 = (int)(utcNow5 - P20._noHandlerSince).TotalSeconds;
								text16 = text17 + num4.ToString();
							}
							array6[num31] = text16;
							GameBridge.Log(string.Concat(array6));
							if (flag35 && !flag31)
							{
								GameBridge.Log(string.Concat(new string[]
								{
									"p20_load_stall kind=no_handlers placed=",
									num13.ToString(),
									" handlers=",
									num14.ToString(),
									" expect=",
									P20._expectItems.ToString()
								}));
							}
							P20.ShowStallUI(text15);
						}
					}
				}
				if (flag16 != P20._dlgPrev || flag16)
				{
					if (flag16 != P20._dlgPrev)
					{
						string[] array9 = new string[6];
						array9[0] = "p20_dialog seen=";
						int num34 = 1;
						int num4 = ((flag16) ? 1 : 0);
						array9[num34] = num4.ToString();
						array9[2] = " edit=";
						int num35 = 3;
						num4 = ((flag15) ? 1 : 0);
						array9[num35] = num4.ToString();
						array9[4] = " armed=";
						int num36 = 5;
						num4 = ((P20._armed) ? 1 : 0);
						array9[num36] = num4.ToString();
						GameBridge.Log(string.Concat(array9));
					}
					P20._dlgPrev = flag16;
				}
				if (flag15)
				{
					P20._editSeen = true;
					P20._editGoneFrames = 0;
				}
				else if (P20._editSeen)
				{
					P20._editGoneFrames++;
				}
				if (P20._editSeen && P20._editGoneFrames >= 2)
				{
					P20._editGoneFrames = 0;
					P20.ExitFlow("edit_closed");
				}
				if (flag14 && DateTime.UtcNow >= P20._nextProgressAt)
				{
					P20._nextProgressAt = DateTime.UtcNow.AddSeconds(5.0);
					string text;
					int num37 = GameBridge.PlacedRoomObjectCount(out text);
					if (num37 > P20._maxPlaced)
					{
						P20._maxPlaced = num37;
					}
					string text22 = null;
					int num4;
					try
					{
						if (!RoomProbe.TryMemoryName(out text22, out num4) || string.IsNullOrEmpty(text22))
						{
							text22 = RoomProbe.CachedName;
						}
					}
					catch
					{
					}
					string[] array10 = new string[14];
					array10[0] = "p20_progress placed=";
					array10[1] = num37.ToString();
					array10[2] = " max=";
					array10[3] = P20._maxPlaced.ToString();
					array10[4] = " handlers=";
					int num38 = 5;
					num4 = RoomProbe.CountHandlers();
					array10[num38] = num4.ToString();
					array10[6] = " expect=";
					array10[7] = P20._expectItems.ToString();
					array10[8] = " ready=";
					int num39 = 9;
					num4 = ((flag20) ? 1 : 0);
					array10[num39] = num4.ToString();
					array10[10] = " name=";
					array10[11] = text22 ?? "-";
					array10[12] = " cache_name=";
					array10[13] = P20._guestName ?? "-";
					GameBridge.Log(string.Concat(array10));
					if (P20._expectItems > 0 && num37 < P20._expectItems && !P20._injIncLogged)
					{
						P20._injIncLogged = true;
						GameBridge.Log("inject_incomplete placed=" + num37.ToString() + " expect=" + P20._expectItems.ToString() + " scene=" + GameBridge.ActiveSceneName());
					}
				}
				if (flag14 && P20._loadedLogged && P20._roomAt != DateTime.MinValue && (DateTime.UtcNow - P20._roomAt).TotalSeconds >= 8.0)
				{
					string text;
					int num40 = GameBridge.PlacedRoomObjectCount(out text);
					int num41 = RoomProbe.CountHandlers();
					if (num40 <= 0 && num41 <= 0)
					{
						GameBridge.Log("p20_load_fail placed=" + num40.ToString() + " handlers=" + num41.ToString());
						P20.Restore("load_fail");
					}
					P20._roomAt = DateTime.MinValue;
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000346 RID: 838 RVA: 0x0004F94C File Offset: 0x0004DB4C
		private static void SnapshotFields(object obj)
		{
			P20._origFields = new Dictionary<string, object>(StringComparer.Ordinal);
			foreach (string text in P20.SaveFieldNames)
			{
				try
				{
					P20._origFields[text] = GameBridge.Prop(obj, text);
				}
				catch
				{
				}
			}
		}

		// Token: 0x06000347 RID: 839 RVA: 0x0004F9A8 File Offset: 0x0004DBA8
		private static bool CopyFieldsInPlace(object dst, object src, out string detail)
		{
			detail = null;
			int num = 0;
			foreach (string text in P20.SaveFieldNames)
			{
				object obj = null;
				try
				{
					obj = GameBridge.Prop(src, text);
				}
				catch
				{
				}
				if (obj != null)
				{
					if (GameBridge.SetProp(dst, text, obj))
					{
						num++;
					}
					else
					{
						detail = "field_set_fail:" + text;
					}
				}
			}
			if (!P20._swapDiagLogged)
			{
				P20._swapDiagLogged = true;
				string[] array = new string[8];
				array[0] = "p20_swap item_class=";
				array[1] = dst.GetType().Name;
				array[2] = " save_class=";
				array[3] = src.GetType().Name;
				array[4] = " fields=";
				array[5] = num.ToString();
				array[6] = "/";
				int num2 = 7;
				int i = P20.SaveFieldNames.Length;
				array[num2] = i.ToString();
				GameBridge.Log(string.Concat(array));
			}
			return num > 0 && detail == null;
		}

		// Token: 0x06000348 RID: 840 RVA: 0x0004FA98 File Offset: 0x0004DC98
		private static bool SwapRepo(object save, out string detail)
		{
			detail = null;
			object obj = P20.Repo();
			if (obj == null)
			{
				detail = "repo_null";
				return false;
			}
			IntPtr intPtr = P20.DatasPtr(obj);
			if (intPtr == IntPtr.Zero)
			{
				detail = "datas_null";
				return false;
			}
			Type type = GameBridge.T("RoomSaveDataV2");
			object obj2 = GameBridge.ManagedListFor(intPtr, type);
			if (obj2 == null)
			{
				detail = "wrap_null";
				return false;
			}
			for (int i = 0; i < 256; i++)
			{
				object item = P20.GetItem(obj2, i);
				if (item == null)
				{
					break;
				}
				int num2;
				int num = GameBridge.SaveRoomId(item, out num2);
				if (num2 == P20._armSlot || num == P20._armRoomId)
				{
					P20._oldIndex = i;
					P20._oldObj = item;
					break;
				}
			}
			if (P20._oldIndex < 0)
			{
				detail = "slot_not_found";
				return false;
			}
			int num4;
			int num3 = GameBridge.SaveRoomId(P20._oldObj, out num4);
			P20._oldCount = ((P20._oldObj != null) ? GameBridge.SaveItemCount(P20._oldObj) : (-1));
			GameBridge.Log("p20_old_count slot=" + P20._armSlot.ToString() + " items=" + P20._oldCount.ToString());
			P20.SnapshotFields(P20._oldObj);
			string text;
			if (!P20.CopyFieldsInPlace(P20._oldObj, save, out text))
			{
				detail = "field_copy_fail " + (text ?? "-");
				return false;
			}
			int num6;
			int num5 = GameBridge.SaveRoomId(P20._oldObj, out num6);
			GameBridge.Log(string.Concat(new string[]
			{
				"p20_replace slot=",
				P20._armSlot.ToString(),
				" index=",
				P20._oldIndex.ToString(),
				" ok=1 field_copy=1 old_roomid=",
				num3.ToString(),
				" new_roomid=",
				num5.ToString(),
				" new_slot=",
				num6.ToString(),
				" io=0"
			}));
			if (num5 != P20._armRoomId)
			{
				detail = "field_copy_fail_room";
				return false;
			}
			return true;
		}

		// Token: 0x06000349 RID: 841 RVA: 0x0004FC74 File Offset: 0x0004DE74
		private static object Repo()
		{
			object obj2;
			try
			{
				Type type = GameBridge.T("IRoomSaveDataV2LocalFileRepository");
				object obj = ((type == null) ? null : GameBridge.Resolve(type));
				if (obj == null)
				{
					Type type2 = GameBridge.T("RoomSaveDataV2LocalFileRepository");
					if (type2 != null)
					{
						obj = GameBridge.FindObject(type2);
					}
				}
				obj2 = obj;
			}
			catch
			{
				obj2 = null;
			}
			return obj2;
		}

		// Token: 0x0600034A RID: 842 RVA: 0x0004FCD8 File Offset: 0x0004DED8
		private static IntPtr DatasPtr(object repo)
		{
			IntPtr intPtr;
			try
			{
				long num = GameBridge.PtrOf(repo);
				if (num == 0L)
				{
					intPtr = IntPtr.Zero;
				}
				else
				{
					intPtr = GameBridge.NativeObjectField((IntPtr)num, "_datas");
				}
			}
			catch
			{
				intPtr = IntPtr.Zero;
			}
			return intPtr;
		}

		// Token: 0x0600034B RID: 843 RVA: 0x0004FD24 File Offset: 0x0004DF24
		private static object GetItem(object wrap, int index)
		{
			try
			{
				foreach (MethodInfo methodInfo in wrap.GetType().GetMethods((BindingFlags)52))
				{
					if (!(methodInfo.Name != "get_Item") && methodInfo.GetParameters().Length == 1)
					{
						return methodInfo.Invoke(wrap, new object[] { index });
					}
				}
			}
			catch
			{
			}
			return null;
		}

		// Token: 0x0600034C RID: 844 RVA: 0x0004FDA0 File Offset: 0x0004DFA0
		private static bool SetItem(object wrap, int index, object value)
		{
			try
			{
				foreach (MethodInfo methodInfo in wrap.GetType().GetMethods((BindingFlags)52))
				{
					if (!(methodInfo.Name != "set_Item") && methodInfo.GetParameters().Length == 2)
					{
						methodInfo.Invoke(wrap, new object[] { index, value });
						return true;
					}
				}
				PropertyInfo property = wrap.GetType().GetProperty("Item", (BindingFlags)52);
				if (property != null)
				{
					property.SetValue(wrap, value, new object[] { index });
					return true;
				}
			}
			catch
			{
			}
			return false;
		}

		// Token: 0x0600034D RID: 845 RVA: 0x0004FE5C File Offset: 0x0004E05C
		// d288: record the guest's own selected room BEFORE the join arms. The config-mode paths
		// (ArmBytes -> ArmPendingNow / TryConfigArm) never call SelectMemory, so _origSelect stayed at its
		// default -1; the exit flow (Flow.ExitOwnRoom) then selected room -1, the game loaded that empty
		// "-1" slot and saved RoomSaveDataV2_-1.bin -> an extra room card in the friend's room list, and
		// p26_exit_own timed out (own_expect 39 items vs placed 5).
		private static void CaptureOrigSelect()
		{
			try
			{
				int cur = -1;
				if (GameBridge.TryReadCurrentSelectUserRoomId(out cur) && cur >= 0) P20._origSelect = cur;
			}
			catch
			{
			}
		}

		private static bool SelectMemory(int id, out string via)
		{
			via = "-";
			bool flag;
			try
			{
				int num = -1;
				try
				{
					GameBridge.TryReadCurrentSelectUserRoomId(out num);
				}
				catch
				{
				}
				// d288: room id 0 is a valid own room (was `num > 0`, which mapped room 0 to -1) and do not
				// clobber an already captured origSelect (restore path calls SelectMemory again).
				if (P20._origSelect < 0 && num >= 0) { P20._origSelect = num; }
				if (num == id)
				{
					via = "already";
					flag = true;
				}
				else
				{
					string text;
					string text2;
					bool flag2 = GameBridge.PushSelectUserRoomId(id, out text, out text2);
					if (flag2)
					{
						via = "push:" + (text ?? "-");
					}
					if (!flag2)
					{
						string text3;
						bool flag3 = GameBridge.SetSelectUserRoomIdDirect(id, out text3);
						via = "direct:" + (text3 ?? "-");
						if (!flag3)
						{
							via += (string.IsNullOrEmpty(text2) ? "" : (" perr=" + text2));
							return false;
						}
					}
					int num2 = -1;
					try
					{
						GameBridge.TryReadCurrentSelectUserRoomId(out num2);
					}
					catch
					{
					}
					flag = num2 == id;
				}
			}
			catch (Exception ex)
			{
				via = "ex:" + ex.GetType().Name;
				flag = false;
			}
			return flag;
		}

		// Token: 0x06000350 RID: 848 RVA: 0x000502C8 File Offset: 0x0004E4C8
		private static string SaveName(object save)
		{
			string text;
			try
			{
				object obj = GameBridge.Prop(save, "UserRoomDataWrapper");
				object obj2 = ((obj == null) ? null : GameBridge.Prop(obj, "UserRoomData"));
				text = ((obj2 == null) ? null : GameBridge.Prop(obj2, "RoomName")) as string;
			}
			catch
			{
				text = null;
			}
			return text;
		}

		// ---------------- d304: guest return-to-own-room flow (host_left / peer_lost / manual reset / watchdog) ----------------
		// d303 fixed the watchdog path only with a bare title push; PeerLost(host_left) and OnManualReset had none, so a
		// guest kept standing in the injected host room scene (d303 log 06:06:19 host_left -> 06:06:47 / 06:07:18 the game
		// saved that scene into guest slot 2: RoomSaveDataV2_2.bin 5792B/0 items -> 9904B/14 host items, guard_skip
		// reason=not_guest because GuestSession was already cleared).
		// OwnReturn: [dialog accept if any] -> close edit (if open) -> title -> home -> select own slot -> enter own room,
		// with SaveFileGuard.Shield active the whole time (any slot write during the window is rolled back from snapshot).
		private static int _ownRetStage;
		private static int _ownRetSlot = -1;
		private static DateTime _ownRetAt = DateTime.MinValue;
		private static DateTime _ownRetNextAt = DateTime.MinValue;
		private static DateTime _ownRetUntil = DateTime.MinValue;
		private static DateTime _ownRetLogAt = DateTime.MinValue;
		private static int _ownRetTry;
		private static int _ownRetTitleN;

		// d311: true while ReturnToOwnRoom/OwnReturnTick is running (guest footer keeps native 保存/取消 hidden meanwhile).
		public static bool ReturnInProgress
		{
			get { try { return P20._ownRetStage > 0; } catch { return false; } }
		}

		public static bool HasReturnSlot
		{
			get
			{
				try { return P20._ownRetSlot >= 0 || P20._origSelect >= 0 || P20._armSlot >= 0; } catch { return false; }
			}
		}

		public static void ReturnToOwnRoom(string why)
		{
			try
			{
				DateTime now = DateTime.UtcNow;
				if (P20._ownRetStage > 0 && now < P20._ownRetUntil)
				{
					return;
				}
				bool inRoom = false;
				try
				{
					inRoom = GameBridge.IsActiveScene("S_RoomScene") || GameBridge.IsEditSceneLoaded() || GameBridge.IsActiveScene("S_RoomEditScene");
				}
				catch { }
				if (!inRoom)
				{
					GameBridge.Log("own_return skip reason=not_in_room scene=" + GameBridge.ActiveSceneName() + " why=" + (why ?? "-"));
					return;
				}
				int slot = -1;
				if (P20._ownRetSlot >= 0) slot = P20._ownRetSlot;
				if (slot < 0 && P20._origSelect >= 0) slot = P20._origSelect;
				if (slot < 0 && P20._armSlot >= 0) slot = P20._armSlot;
				P20._ownRetSlot = slot;
				P20._ownRetTry = 0;
				P20._ownRetTitleN = 0;
				P20._ownRetAt = now;
				P20._ownRetNextAt = DateTime.MinValue;
				P20._ownRetUntil = now.AddSeconds(35.0);
				P20._ownRetStage = 1;
				try { ConfigHook.Suspended = true; } catch { }
				try { EnterRoom.SetHostUrd(null); } catch { }
				try { SaveFileGuard.ShieldSnapshot("own_return"); } catch { }
				GameBridge.Log("own_return start slot=" + slot.ToString() + " why=" + (why ?? "-") + " scene=" + GameBridge.ActiveSceneName() + " edit=" + (GameBridge.IsEditSceneLoaded() ? 1 : 0));
				P20.OwnReturnTick();
			}
			catch (Exception e)
			{
				GameBridge.Log("own_return fail stage=start err=" + e.GetType().Name);
			}
		}

		private static void OwnReturnTick()
		{
			if (P20._ownRetStage <= 0) return;
			DateTime now = DateTime.UtcNow;
			if (now > P20._ownRetUntil)
			{
				P20._ownRetStage = 0;
				try { SaveFileGuard.ShieldOff("own_return_timeout"); } catch { }
				GameBridge.Log("own_return fail reason=timeout slot=" + P20._ownRetSlot.ToString());
				P20._ownRetSlot = -1; P20._origSelect = -1; P20._armSlot = -1;
				return;
			}
			try { SaveFileGuard.ShieldTick(true); } catch { }
			try
			{
				bool editL = false, roomA = false, homeA = false, titleA = false, dlgL = false, editA = false;
				try
				{
					editA = GameBridge.IsActiveScene("S_RoomEditScene");
					editL = GameBridge.IsEditSceneLoaded() || editA;
					roomA = GameBridge.IsActiveScene("S_RoomScene");
					homeA = GameBridge.IsActiveScene("S_HomeScene");
					titleA = GameBridge.IsActiveScene("S_TitleScene");
					dlgL = GameBridge.IsSceneLoaded("S_DialogScene");
				}
				catch { }
				if (now >= P20._ownRetLogAt)
				{
					P20._ownRetLogAt = now.AddSeconds(1.5);
					GameBridge.Log("own_return wait stage=" + P20._ownRetStage.ToString() + " scene=" + GameBridge.ActiveSceneName() +
						" edit=" + (editL ? 1 : 0) + " room=" + (roomA ? 1 : 0) + " home=" + (homeA ? 1 : 0) + " title=" + (titleA ? 1 : 0) + " dlg=" + (dlgL ? 1 : 0) +
						" try=" + P20._ownRetTry.ToString());
				}
				if (P20._ownRetStage == 1)
				{
					if (dlgL)
					{
						if (now >= P20._ownRetNextAt)
						{
							P20._ownRetNextAt = now.AddMilliseconds(700);
							string dInfo;
							bool cok = GameBridge.ClickDialogAccept(out dInfo);
							GameBridge.Log("own_return dialog_accept ok=" + (cok ? 1 : 0) + " " + (dInfo ?? "-"));
						}
						return;
					}
					// d326: IsEditSceneLoaded() can stay true after the edit was left (stale S_RoomEditScene loaded flag /
					// FindEditSceneName) while the active scene is already S_HomeScene (23:49:55 host_left: home=1 room=0
					// edit=1 for 34s -> title_push x33 -> own_return timeout). Active HomeScene + no active edit/room = left.
					bool leftEdit = (!editL && !roomA) || (homeA && !roomA && !editA);
					if (leftEdit)
					{
						if (homeA || titleA) { P20._ownRetStage = 2; P20._ownRetNextAt = DateTime.MinValue; }
						return;
					}
					if (now < P20._ownRetNextAt) return;
					P20._ownRetNextAt = now.AddMilliseconds(1200);
					P20._ownRetTry++;
					if (editL && P20._ownRetTry <= 3)
					{
						string cerr = null;
						bool creq = false;
						try { creq = GameBridge.PushCloseRoomEdit(out cerr); } catch { cerr = "ex"; }
						GameBridge.Log("own_return close_edit req=" + (creq ? 1 : 0) + " try=" + P20._ownRetTry.ToString() + " err=" + (cerr ?? "-"));
						// d311: push_method_missing is permanent (method not resolvable in this build) - don't burn 3 tries (~3.6s),
						// jump straight to the title push on the next frame.
						if (!creq && cerr == "push_method_missing") { P20._ownRetTry = 4; P20._ownRetNextAt = DateTime.MinValue; }
						return;
					}
					string via = null, err = null;
					bool ok = false;
					try { ok = GameBridge.PushMoveToTitleRequest(out via, out err); } catch { via = "ex"; }
					GameBridge.Log("own_return title_push=" + (ok ? 1 : 0) + " via=" + (via ?? "-") + " try=" + P20._ownRetTry.ToString() + (string.IsNullOrEmpty(err) ? "" : " err=" + err));
					return;
				}
				if (P20._ownRetStage == 2)
				{
					if (!homeA)
					{
						if (titleA)
						{
							if (now >= P20._ownRetNextAt)
							{
								P20._ownRetNextAt = now.AddMilliseconds(500);
								P20._ownRetTitleN++;
								string via = null;
								bool ok = false;
								try { ok = GameBridge.PushTitleSequenceNext(out via, out _); } catch { via = "ex"; }
								if (P20._ownRetTitleN == 1 || P20._ownRetTitleN % 6 == 0)
									GameBridge.Log("own_return title_next n=" + P20._ownRetTitleN.ToString() + " ok=" + (ok ? 1 : 0) + " via=" + (via ?? "-"));
								if (P20._ownRetTitleN >= 12)
								{
									try { GameBridge.ClickTitleStart(out via, out _); } catch { }
								}
							}
							return;
						}
						if (editL || roomA) { P20._ownRetStage = 1; P20._ownRetNextAt = DateTime.MinValue; }
						return;
					}
					if (now < P20._ownRetNextAt) return;
					P20._ownRetNextAt = now.AddSeconds(3.0);
					int sel = P20._ownRetSlot;
					if (sel < 0)
					{
						P20._ownRetStage = 0;
						try { SaveFileGuard.ShieldOff("own_return_noslot"); } catch { }
						GameBridge.Log("own_return fail reason=no_slot");
						return;
					}
					string svia = null;
					bool sok = false;
					try { sok = GameBridge.SetSelectUserRoomIdDirect(sel, out svia); } catch { svia = "ex"; }
					string rvia = null, rerr = null;
					bool rok = false;
					try { rok = GameBridge.PushMoveToRoomRequest(out rvia, out rerr); } catch { rvia = "ex"; rerr = "ex"; }
					GameBridge.Log("own_return home select=" + sel.ToString() + " select_ok=" + (sok ? 1 : 0) + " via=" + (svia ?? "-") +
						" push=" + (rok ? 1 : 0) + " via2=" + (rvia ?? "-") + (string.IsNullOrEmpty(rerr) ? "" : " err=" + rerr));
					if (rok) { P20._ownRetStage = 3; P20._ownRetNextAt = now.AddMilliseconds(1500); }
					return;
				}
				if (P20._ownRetStage == 3)
				{
					if (!roomA)
					{
						// d324: the move request pushed while the edit->title->home transition was still settling can be
						// dropped by the game (2026-12-19 23:26 session: home=1 room=0 edit=0 for 34s until timeout).
						// Re-select our slot and re-push the room request every 3s while sitting in HomeScene.
						if (homeA && now >= P20._ownRetNextAt)
						{
							P20._ownRetNextAt = now.AddSeconds(3.0);
							int sel3 = P20._ownRetSlot;
							if (sel3 >= 0)
							{
								string sv3 = null, rv3 = null, re3 = null;
								bool s3 = false, r3 = false;
								try { s3 = GameBridge.SetSelectUserRoomIdDirect(sel3, out sv3); } catch { sv3 = "ex"; }
								try { r3 = GameBridge.PushMoveToRoomRequest(out rv3, out re3); } catch { rv3 = "ex"; re3 = "ex"; }
								GameBridge.Log("own_return retry_room select=" + sel3.ToString() + " select_ok=" + (s3 ? 1 : 0) + " via=" + (sv3 ?? "-") +
									" push=" + (r3 ? 1 : 0) + " via2=" + (rv3 ?? "-") + (string.IsNullOrEmpty(re3) ? "" : " err=" + re3));
							}
						}
						return;
					}
					if (now < P20._ownRetNextAt) return;
					int placed = -1, handlers = -1;
					try { placed = GameBridge.PlacedRoomObjectCount(out _); } catch { }
					try { handlers = GameBridge.CountHandlersInScene(GameBridge.ActiveSceneName()); } catch { }
					P20._ownRetStage = 0;
					try { SaveFileGuard.ShieldOff("own_return_done"); } catch { }
					GameBridge.Log("own_return ok=1 slot=" + P20._ownRetSlot.ToString() + " scene=" + GameBridge.ActiveSceneName() +
						" placed=" + placed.ToString() + " handlers=" + handlers.ToString() + " el=" + ((int)Math.Max(0.0, (DateTime.UtcNow - P20._ownRetAt).TotalSeconds)).ToString());
					P20._ownRetSlot = -1; P20._origSelect = -1; P20._armSlot = -1;
					return;
				}
			}
			catch (Exception e)
			{
				GameBridge.Log("own_return fail stage=" + P20._ownRetStage.ToString() + " err=" + e.GetType().Name);
			}
		}

		// ---------------- d303: exit/re-enter state hygiene ----------------
		// Root cause chain (d302 log 05:24:42..05:27:39):
		//  guest leaves edit -> ExitFlow("edit_closed") -> ExitOwnRoom waits for own room. Guest own room slot 1
		//  is EMPTY (save dump: 0 items -> placed=0/handlers=4); the old num29>0 gate never passed ->
		//  p26_exit_own timeout -> exit_fail_soft. ExitFlow had set _editSeen=true/_exitDone=true, and the guest
		//  ArmPendingNow path never reset them (only 5 fields) -> next join hit the edit-gone detector 80ms in:
		//  ExitFlow re-ran SetExiting("exit_room") every 2 frames (161 log lines) -> Watchdog exit_timeout 12s ->
		//  ForceIdle. AutoEditTick (not gated by _armed) then kept pushing edit with stale _expectItems in the
		//  injected room => S_RoomScene <-> S_RoomEditScene loop (guest stuck, cannot exit).
		private static DateTime _ownExpectLogAt = DateTime.MinValue;

		private static void ResetEntryState(string why)
		{
			try
			{
				P20._ownRetStage = 0;
				try { SaveFileGuard.ShieldOff("new_arm"); } catch { }
				// exit flow state
				if (P20._flow == P20.Flow.ExitTitleWait || P20._flow == P20.Flow.ExitTitleNext || P20._flow == P20.Flow.ExitHomeWait || P20._flow == P20.Flow.ExitOwnRoom) P20._flow = P20.Flow.None;
				P20._flowTries = 0;
				P20._flowNext = DateTime.MinValue;
				P20._exitDone = false;
				P20._exitPushN = 0;
				P20._exitPreSince = DateTime.MinValue;
				P20._exitSceneGoneLogged = false;
				P20._exitHChanges = 0;
				P20._exitH = -2147483648;
				// edit / enter detection
				P20._editSeen = false;
				P20._editGoneFrames = 0;
				P20._editPushed = false;
				P20._entered = false;
				P20._loadedLogged = false;
				P20._roomSeen = false;
				P20._roomStableAt = DateTime.MinValue;
				P20._armedAt = DateTime.UtcNow;
				P20._watchdogFired = false;
				P20._stallSince = DateTime.MinValue;
				P20._stallHandlers = -1;
				P20._stallLoadSince = DateTime.MinValue;
				P20._stallShown = false;
				P20._stallCount = 0;
				P20._stallKind = null;
				P20._browseOnly = false;
				P20._slowBannerShown = false;
				P20._dlgPrev = false;
				// auto-edit state machine (TriggerEditAuto / AutoEditTick)
				P20._expectHandlers = -1;
				P20._eaStartedForRoom = false;
				P20._eaOkLogged = false;
				P20._eaStopped = false;
				P20._eaStartLogged = false;
				P20._eaFailLogged = false;
				P20._eaReadyLogged = false;
				P20._eaGateLogged = false;
				P20._eaRelaxLogged = false;
				P20._eaDrainLogged = false;
				P20._eaStart = DateTime.MinValue;
				P20._eaGoodAt = DateTime.MinValue;
				P20._eaDwellAt = DateTime.MinValue;
				P20._eaPushAt = DateTime.MinValue;
				P20._eaStageAt = DateTime.MinValue;
				P20._eaStage = 0;
				P20._eaTries = 0;
				P20._eaPushCount = 0;
				P20._eaSrc = "-";
				GameBridge.Log("entry_reset=1 why=" + (why ?? "-"));
			}
			catch { }
		}

		private static void ClearExitResidue(string why)
		{
			try
			{
				P20._editSeen = false;
				P20._editGoneFrames = 0;
				P20._editPushed = false;
				P20._entered = false;
				P20._watchdogFired = false;
				P20._expectItems = -1;
				P20._expectHandlers = -1;
				P20._eaStartedForRoom = false;
				P20._eaOkLogged = false;
				P20._eaStopped = false;
				P20._eaStartLogged = false;
				P20._eaFailLogged = false;
				P20._eaReadyLogged = false;
				P20._eaGateLogged = false;
				P20._eaStart = DateTime.MinValue;
				P20._eaGoodAt = DateTime.MinValue;
				P20._eaDwellAt = DateTime.MinValue;
				P20._eaPushAt = DateTime.MinValue;
				P20._eaStageAt = DateTime.MinValue;
				P20._eaStage = 0;
				P20._eaTries = 0;
				P20._eaPushCount = 0;
				P20._exitPushN = 0;
				P20._exitPreSince = DateTime.MinValue;
				P20._irStage = 0;
				P20._flow = P20.Flow.None;
				GameBridge.Log("exit_residue_clear=1 why=" + (why ?? "-"));
			}
			catch { }
		}

		public static void AbortForWatchdog(string why)
		{
			try
			{
				P20._armed = false;
				P20._restored = false;
				P20._armFromMemory = false;
				P20._exitDone = true;
				P20.ClearPendingArm(why);
				P20.ClearExitResidue(why);
				GameBridge.Log("p20_watchdog_clean=1 why=" + (why ?? "-"));
			}
			catch { }
		}

		// ---------------- d307: full mod-side P20 reset on session exit ----------------
		// User requirement: when a session ends, ALL mod data must return to its initial state (no session-only
		// state may leak into the next room join). P20 holds ~200 static runtime fields; instead of patching them
		// one by one on every exit path, reset every static field to its default here. Fields that are readonly
		// collections are cleared. Only the own-room return slot hints are preserved: PeerLost / OnManualReset /
		// ResetFromWatchdog call P20.Restore -> ResetRoomState (this reset) -> ReturnToOwnRoom, which still needs
		// the guest's own slot id; ReturnToOwnRoom clears them when the return finishes.
		private static string _resetWhenDisarmedWhy;

		public static void RequestRuntimeReset(string why)
		{
			try { P20._resetWhenDisarmedWhy = why ?? "exit"; } catch { }
		}

		public static void ResetRuntimeState(string why)
		{
			try
			{
				int n = 0;
				string[] keep = new string[] { "_ownRetSlot", "_origSelect", "_armSlot", "_resetWhenDisarmedWhy" };
				FieldInfo[] fs = typeof(P20).GetFields(BindingFlags.Static | BindingFlags.Public | BindingFlags.NonPublic);
				for (int fi = 0; fi < fs.Length; fi++)
				{
					FieldInfo f = fs[fi];
					try
					{
						if (f.IsLiteral) continue;
						bool skip = false;
						for (int ki = 0; ki < keep.Length; ki++) if (f.Name == keep[ki]) { skip = true; break; }
						if (skip) continue;
						Type ft = f.FieldType;
						// Collections (Dictionary/List/HashSet/Queue ...) are cleared in place, never nulled:
						// other code assumes the static containers stay non-null across sessions.
						MethodInfo clr = ft.GetMethod("Clear", Type.EmptyTypes);
						if (clr != null)
						{
							object cur = f.GetValue(null);
							if (cur != null) { try { clr.Invoke(cur, null); n++; } catch { } }
							continue;
						}
						if (f.IsInitOnly) continue;
						if (ft == typeof(string)) { f.SetValue(null, ""); n++; }
						else if (ft.IsValueType) { f.SetValue(null, Activator.CreateInstance(ft)); n++; }
						else if (ft.IsArray) { f.SetValue(null, Array.CreateInstance(ft.GetElementType(), 0)); n++; }
						else { f.SetValue(null, null); n++; }
					}
					catch { }
				}
				GameBridge.Log("p20_runtime_reset fields=" + n.ToString() + " why=" + (why ?? "-"));
			}
			catch { }
		}

		// Token: 0x06000352 RID: 850 RVA: 0x00050520 File Offset: 0x0004E720
		private static void Disarm(string why)
		{
			if (!P20._armed)
			{
				return;
			}
			P20._armed = false;
			P20._restored = false;
			P20._armFromMemory = false;
			GameBridge.Log("p20_armed=0 select=" + P20._origSelect.ToString() + " why=" + (why ?? "-"));
			P20._origSelect = -1;
		}

		// Token: 0x06000353 RID: 851 RVA: 0x00050570 File Offset: 0x0004E770


		// Token: 0x06000355 RID: 853 RVA: 0x000507D4 File Offset: 0x0004E9D4

		// Token: 0x1700002B RID: 43
		// (get) Token: 0x06000356 RID: 854 RVA: 0x0005086C File Offset: 0x0004EA6C

		// Token: 0x06000357 RID: 855 RVA: 0x00050874 File Offset: 0x0004EA74
		public static void ForceUnlock(string via)
		{
			try
			{
				int num = -1;
				try
				{
					GameBridge.TryReadCurrentSelectUserRoomId(out num);
				}
				catch
				{
				}
				bool flag = false;
				try
				{
					flag = GameBridge.IsActiveScene("S_RoomScene");
				}
				catch
				{
				}
				string text = null;
				if (P20._injectLive)
				{
					text = "inject";
				}
				else if (!flag)
				{
					text = "room";
				}
				else if (P20._armSlot >= 0 && num != P20._armSlot)
				{
					text = "select";
				}
				if (text != null)
				{
					GameBridge.Log("save_unlock_manual=0 reason=" + text + " select=" + num.ToString());
				}
				else
				{
					P20._injectLive = false;
					P20._urdRestored = true;
					P20._urdPending = false;
					GuestSession.Clear(true, "force_unlock");
					P20.ClearPendingArm("force");
					GameBridge.Log("save_unlock_manual=1 select=" + num.ToString() + " via=" + (via ?? "-"));
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("save_unlock_manual=0 reason=ex err=" + ex.GetType().Name);
			}
		}

		// Token: 0x1700002C RID: 44
		// (get) Token: 0x06000358 RID: 856 RVA: 0x00050988 File Offset: 0x0004EB88

		// Token: 0x06000359 RID: 857 RVA: 0x00050990 File Offset: 0x0004EB90
		private static bool PreinjectBackup(int slot)
		{
			if (!P20.PreinjectOn)
			{
				GameBridge.Log("preinject_skip slot=" + slot.ToString() + " reason=disabled");
				return true;
			}
			bool flag;
			try
			{
				if (Environment.GetEnvironmentVariable("GOGH_PREINJECT_OFF") == "1")
				{
					GameBridge.Log("preinject_skip slot=" + slot.ToString() + " reason=env");
					flag = true;
				}
				else
				{
					string text = Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + slot.ToString() + ".bin");
					GameBridge.Log("preinject slot=" + slot.ToString() + " ok=" + ((File.Exists(text)) ? 1 : 0).ToString());
					if (!File.Exists(text))
					{
						GameBridge.Log("preinject_fail slot=" + slot.ToString() + " dst=- err=src_missing");
						flag = false;
					}
					else
					{
						string text2 = Path.Combine(SaveStore.BackupRoot(), "preinject");
						Directory.CreateDirectory(text2);
						string text3 = Path.Combine(text2, string.Concat(new string[]
						{
							"RoomSaveDataV2_",
							slot.ToString(),
							"_",
							DateTime.Now.ToString("yyyyMMddHHmmss"),
							".bin"
						}));
						File.Copy(text, text3, true);
						FileInfo fileInfo = new FileInfo(text);
						FileInfo fileInfo2 = new FileInfo(text3);
						string text4 = P20.FileSha8(text);
						string text5 = P20.FileSha8(text3);
						if (fileInfo.Length != fileInfo2.Length || text4 != text5 || text4 == "err")
						{
							GameBridge.Log(string.Concat(new string[]
							{
								"preinject_fail slot=",
								slot.ToString(),
								" dst=",
								GameBridge.SafePath(text3),
								" err=verify size=",
								fileInfo2.Length.ToString(),
								"/",
								fileInfo.Length.ToString(),
								" sha=",
								text5,
								"/",
								text4
							}));
							flag = false;
						}
						else
						{
							GameBridge.Log(string.Concat(new string[]
							{
								"preinject_backup path=",
								GameBridge.SafePath(text3),
								" sha8=",
								text5,
								" size=",
								fileInfo2.Length.ToString()
							}));
							flag = true;
						}
					}
				}
			}
			catch (Exception ex)
			{
				GameBridge.Log("preinject_fail slot=" + slot.ToString() + " dst=- err=" + ex.GetType().Name);
				flag = false;
			}
			return flag;
		}

		// Token: 0x0600035A RID: 858 RVA: 0x00050C3C File Offset: 0x0004EE3C
		private static string FileSha8(string path)
		{
			string text;
			try
			{
				using (SHA256 sha = SHA256.Create())
				{
					using (FileStream fileStream = File.OpenRead(path))
					{
						byte[] array = sha.ComputeHash(fileStream);
						StringBuilder stringBuilder = new StringBuilder(16);
						for (int i = 0; i < 4; i++)
						{
							stringBuilder.Append(array[i].ToString("X2"));
						}
						text = stringBuilder.ToString();
					}
				}
			}
			catch
			{
				text = "err";
			}
			return text;
		}


		// Token: 0x0600035D RID: 861 RVA: 0x00050D28 File Offset: 0x0004EF28
		private static void CaptureOrigCur()
		{
			try
			{
				string text;
				string text2;
				P20._origCur = GameBridge.GetCurrentUserRoomData(null, out text, out text2);
				P20._origCurItems = ((P20._origCur == null) ? (-1) : GameBridge.SaveItemCount(P20._origCur));
			}
			catch
			{
				P20._origCur = null;
				P20._origCurItems = -1;
			}
			P20._urdRestored = false;
			P20._urdPending = false;
			try
			{
				GameBridge.Log("p20_orig_cur ok=" + ((P20._origCur != null) ? 1 : 0).ToString() + " items=" + P20._origCurItems.ToString());
			}
			catch
			{
			}
		}

		// Token: 0x0600035E RID: 862 RVA: 0x00050DCC File Offset: 0x0004EFCC
		private static int CurrentItemsNow()
		{
			int num;
			try
			{
				string text;
				string text2;
				object currentUserRoomData = GameBridge.GetCurrentUserRoomData(null, out text, out text2);
				num = ((currentUserRoomData == null) ? (-1) : GameBridge.SaveItemCount(currentUserRoomData));
			}
			catch
			{
				num = -1;
			}
			return num;
		}

		// Token: 0x0600035F RID: 863 RVA: 0x00050E0C File Offset: 0x0004F00C
		private static void VerifyRestoredItems(object urd)
		{
			int num = 0;
			string text = null;
			try
			{
				object obj = ((urd == null) ? null : GameBridge.Prop(urd, "UserRoomItemPlacementDataList"));
				if (obj == null)
				{
					return;
				}
				Type type = obj.GetType();
				MethodInfo method = type.GetMethod("get_Count");
				MethodInfo method2 = type.GetMethod("get_Item");
				if (method == null || method2 == null)
				{
					return;
				}
				int num2 = Convert.ToInt32(method.Invoke(obj, null));
				for (int i = 0; i < num2; i++)
				{
					try
					{
						object obj2 = method2.Invoke(obj, new object[] { i });
						if (obj2 == null)
						{
							throw new InvalidOperationException("null_item");
						}
						object obj3 = GameBridge.Prop(obj2, "RoomItemPlacementId");
						if (obj3 == null)
						{
							throw new InvalidOperationException("no_pid");
						}
						GameBridge.Prop(obj3, "Id");
						GameBridge.Prop(obj2, "RoomItemId");
					}
					catch (Exception ex)
					{
						num++;
						if (text == null)
						{
							text = (ex.InnerException ?? ex).GetType().Name;
						}
					}
				}
			}
			catch
			{
			}
			if (num > 0)
			{
				GameBridge.Log("restore_skip n=" + num.ToString() + " reason=" + (text ?? "-"));
			}
		}

		// Token: 0x06000360 RID: 864 RVA: 0x00050F58 File Offset: 0x0004F158
		private static bool RestoreUrd(out string err)
		{
			err = null;
			if (!GameBridge.IsActiveScene("S_RoomScene"))
			{
				err = "not_in_room";
				return false;
			}
			if (GameBridge.IsEditSceneLoaded())
			{
				err = "edit_active";
				GameBridge.Log("restore_urd_err ex=- msg=edit_active step=wait scene=" + GameBridge.ActiveSceneName());
				return false;
			}
			object obj = null;
			int num = -1;
			try
			{
				if (P20._oldObj != null)
				{
					string text;
					obj = GameBridge.MakeCurrentWrapper(GameBridge.UserRoomDataOf(P20._oldObj), out text);
					num = ((P20._oldCount >= 0) ? P20._oldCount : GameBridge.SaveItemCount(P20._oldObj));
				}
			}
			catch
			{
				obj = null;
			}
			if (obj == null && P20._origCur != null)
			{
				obj = P20._origCur;
				num = P20._origCurItems;
			}
			if (obj == null)
			{
				err = "no_target";
				return false;
			}
			if (P20._urdExpect >= 0)
			{
				num = P20._urdExpect;
			}
			Exception ex = null;
			bool flag = false;
			try
			{
				object obj2;
				string text2;
				flag = GameBridge.SetCurrentUserRoomData(obj, out obj2, out text2);
				if (!flag)
				{
					err = text2;
				}
			}
			catch (Exception)
			{
				flag = false;
			}
			string text3 = "restore_urd_try via=setcur ok=";
			int i = ((flag) ? 1 : 0);
			GameBridge.Log(text3 + i.ToString() + " err=" + (err ?? "-"));
			if (!flag)
			{
				try
				{
					string text;
					object obj3 = GameBridge.ResolveVarsViaInstaller(out text);
					object obj4 = ((obj3 == null) ? null : GameBridge.GetCurrentRoomDataVariable(obj3));
					if (obj4 != null && GameBridge.SetProp(obj4, "Value", obj))
					{
						flag = true;
					}
				}
				catch (Exception)
				{
				}
				string text4 = "restore_urd_try via=variable ok=";
				i = ((flag) ? 1 : 0);
				GameBridge.Log(text4 + i.ToString());
			}
			if (!flag)
			{
				try
				{
					string text;
					object obj5 = GameBridge.ResolveVarsViaInstaller(out text);
					object obj6 = ((obj5 == null) ? null : GameBridge.GetCurrentRoomDataVariable(obj5));
					if (obj6 != null)
					{
						foreach (MethodInfo methodInfo in obj6.GetType().GetMethods((BindingFlags)52))
						{
							if (methodInfo.GetParameters().Length == 1 && (!(methodInfo.Name != "Set") || !(methodInfo.Name != "set_Value") || !(methodInfo.Name != "SetValue")))
							{
								try
								{
									methodInfo.Invoke(obj6, new object[] { obj });
									flag = true;
									break;
								}
								catch (Exception)
								{
								}
							}
						}
					}
				}
				catch (Exception)
				{
				}
				string text5 = "restore_urd_try via=reflect ok=";
				i = ((flag) ? 1 : 0);
				GameBridge.Log(text5 + i.ToString());
			}
			if (flag)
			{
				try
				{
					P20.VerifyRestoredItems(GameBridge.Prop(obj, "UserRoomData") ?? obj);
				}
				catch
				{
				}
				int num2 = P20.CurrentItemsNow();
				if (num < 0 || num2 == num)
				{
					GameBridge.Log("restore_urd_try via=verify ok=1 expect=" + num.ToString() + " have=" + num2.ToString());
					return true;
				}
				err = "verify_expect" + num.ToString() + "_have" + num2.ToString();
			}
			string text6 = "-";
			if (ex != null)
			{
				Exception innerException = ex.InnerException;
				text6 = string.Concat(new string[]
				{
					ex.GetType().Name,
					":",
					ex.Message ?? "-",
					" inner=",
					(innerException == null) ? "-" : (innerException.GetType().Name + ":" + (innerException.Message ?? "-"))
				});
			}
			string text7 = "-";
			string text8 = "-";
			try
			{
				string text;
				object obj7 = GameBridge.ResolveVarsViaInstaller(out text);
				object obj8 = ((obj7 == null) ? null : GameBridge.GetCurrentRoomDataVariable(obj7));
				if (obj8 != null)
				{
					text7 = obj8.GetType().Name;
				}
			}
			catch
			{
			}
			try
			{
				string text;
				string text9;
				object currentUserRoomData = GameBridge.GetCurrentUserRoomData(null, out text, out text9);
				if (currentUserRoomData != null)
				{
					text8 = currentUserRoomData.GetType().Name;
				}
			}
			catch
			{
			}
			bool flag2 = false;
			try
			{
				object obj2;
				flag2 = GameBridge.InRoomScene(out obj2);
			}
			catch
			{
			}
			string[] array = new string[18];
			array[0] = "restore_urd_err ex=";
			array[1] = text6;
			array[2] = " step=set scene=";
			array[3] = GameBridge.ActiveSceneName();
			array[4] = " active=";
			int num3 = 5;
			i = ((GameBridge.IsActiveScene("S_RoomScene")) ? 1 : 0);
			array[num3] = i.ToString();
			array[6] = " inRoom=";
			int num4 = 7;
			i = ((flag2) ? 1 : 0);
			array[num4] = i.ToString();
			array[8] = " varType=";
			array[9] = text7;
			array[10] = " curType=";
			array[11] = text8;
			array[12] = " expect=";
			array[13] = num.ToString();
			array[14] = " have=";
			int num5 = 15;
			i = P20.CurrentItemsNow();
			array[num5] = i.ToString();
			array[16] = " err=";
			array[17] = err ?? "-";
			GameBridge.Log(string.Concat(array));
			if (!P20._urdReloadPushed)
			{
				P20._urdReloadPushed = true;
				GameBridge.Log("reset_room skip reason=x2_forbidden");
				string text10 = "restore_urd_reload push=0 expect=";
				string text11 = num.ToString();
				string text12 = " have=";
				i = P20.CurrentItemsNow();
				GameBridge.Log(text10 + text11 + text12 + i.ToString());
			}
			err = err ?? "set_failed";
			return false;
		}

		// Token: 0x06000361 RID: 865 RVA: 0x00051494 File Offset: 0x0004F694
		public static void TryUnblockSave()
		{
			if (!P20._injectLive)
			{
				return;
			}
			DateTime utcNow = DateTime.UtcNow;
			if (utcNow < P20._unblockAt)
			{
				return;
			}
			P20._unblockAt = utcNow.AddSeconds(1.0);
			bool repoRestored = P20._repoRestored;
			int num = P20.CurrentItemsNow();
			bool flag = (P20._origCur == null && P20._oldObj == null);
			bool flag2 = P20._urdRestored && P20._urdExpect >= 0 && num == P20._urdExpect;
			bool flag3 = !GameBridge.IsActiveScene("S_RoomScene") && !GameBridge.IsEditSceneLoaded();
			if (repoRestored && flag2 && flag3)
			{
				P20._injectLive = false;
				GameBridge.Log(string.Concat(new string[]
				{
					"save_unblock check=ok expect=",
					P20._urdExpect.ToString(),
					" have=",
					num.ToString(),
					" repo=1 urd=1 room=0"
				}));
				P20._oldObj = null;
				P20._oldIndex = -1;
				P20._armSlot = -1;
				P20._armRoomId = -1;
				P20._origFields = null;
				P20._origWrapper = null;
				P20._origCur = null;
				P20._urdExpect = -1;
				P20._oldCount = -1;
				P20._urdPending = false;
				P20._urdRestored = false;
				P20._repoRestored = false;
				P20._urdHold = false;
				P20._urdTries = 0;
				return;
			}
			if (repoRestored && flag3 && !flag2 && P20._armSlot >= 0)
			{
				if (P20._reloadStart == DateTime.MinValue)
				{
					P20._reloadStart = DateTime.UtcNow;
				}
				if (P20._reloadN >= 3 || (DateTime.UtcNow - P20._reloadStart).TotalSeconds >= 30.0)
				{
					P20._reloadN = 0;
					P20._reloadStart = DateTime.MinValue;
					P20._reloadUntil = DateTime.MinValue;
					P20.ForceUnlock("reload_timeout");
					GameBridge.Log("save_unlock force=1 reason=reload_timeout");
					P20._injectLive = false;
					P20._urdPending = false;
					return;
				}
				if (P20._unlockDeadline == DateTime.MinValue)
				{
					P20._unlockDeadline = DateTime.UtcNow.AddSeconds(60.0);
				}
				if (DateTime.UtcNow >= P20._unlockDeadline)
				{
					P20._unlockDeadline = DateTime.MinValue;
					P20._reloadUntil = DateTime.MinValue;
					P20.ForceUnlock("reload_timeout");
					GameBridge.Log("save_unlock force=1 reason=reload_timeout");
					P20._injectLive = false;
					P20._urdPending = false;
					return;
				}
				if (P20._reloadUntil != DateTime.MinValue)
				{
					int num2 = P20.CurrentItemsNow();
					if (P20._urdExpect >= 0 && num2 == P20._urdExpect)
					{
						P20._urdRestored = true;
						P20._urdPending = false;
						P20._reloadUntil = DateTime.MinValue;
						GameBridge.Log("save_unblock check=ok via=reload expect=" + P20._urdExpect.ToString() + " have=" + num2.ToString());
						GuestSession.Clear(true, "reload_ok");
						P20._injectLive = false;
						return;
					}
					if (DateTime.UtcNow >= P20._reloadUntil)
					{
						P20._reloadUntil = DateTime.MinValue;
					}
				}
			}
			if (utcNow >= P20._unblockLogAt)
			{
				P20._unblockLogAt = utcNow.AddSeconds(5.0);
				if (DateTime.UtcNow >= P20._lockBannerAt)
				{
					P20._lockBannerAt = DateTime.UtcNow.AddSeconds(60.0);
					try
					{
						EnterOverlay.ShowBanner("保存已锁定，请重启游戏");
					}
					catch
					{
					}
					P20._lockBannerN++;
					GameBridge.Log("save_lock_banner=1 n=" + P20._lockBannerN.ToString() + " reason=urd");
				}
				string text = (flag ? "urd_missing" : "urd");
				string text2 = ((!repoRestored) ? "repo" : ((!flag2) ? text : "room"));
				if (!flag2 && P20._urdTries >= 10)
				{
					P20._urdHold = true;
				}
				GameBridge.Log(string.Concat(new string[]
				{
					"save_block_hold reason=",
					flag ? "urd_missing" : "urd",
					" expect=",
					P20._urdExpect.ToString(),
					" have=",
					num.ToString(),
					" repo=",
					((repoRestored) ? 1 : 0).ToString(),
					" urd=",
					((flag2) ? 1 : 0).ToString(),
					" room=",
					((flag3) ? 1 : 0).ToString(),
					" tries=",
					P20._urdTries.ToString()
				}));
				GameBridge.Log(string.Concat(new string[]
				{
					"save_unblock_refused expect=",
					P20._urdExpect.ToString(),
					" have=",
					num.ToString(),
					" reason=",
					text2,
					" repo=",
					((repoRestored) ? 1 : 0).ToString(),
					" urd=",
					((flag2) ? 1 : 0).ToString(),
					" room=",
					((flag3) ? 1 : 0).ToString(),
					" no_target=",
					((flag) ? 1 : 0).ToString()
				}));
			}
		}

		// Token: 0x06000362 RID: 866 RVA: 0x000519E4 File Offset: 0x0004FBE4
		public static void LogSaveSeen(string src)
		{
			P20.LogSaveSeen(src, P20._injectLive);
		}

		// Token: 0x06000363 RID: 867 RVA: 0x000519F4 File Offset: 0x0004FBF4
		public static void LogSaveSeen(string src, bool blocked)
		{
			try
			{
				DateTime utcNow = DateTime.UtcNow;
				DateTime dateTime = ((src == "saver") ? P20._seenSaverAt : ((src == "request") ? P20._seenRequestAt : P20._seenRepoAt));
				if (!(utcNow < dateTime))
				{
					if (src == "saver")
					{
						P20._seenSaverAt = utcNow.AddSeconds(1.0);
					}
					else if (src == "request")
					{
						P20._seenRequestAt = utcNow.AddSeconds(1.0);
					}
					else
					{
						P20._seenRepoAt = utcNow.AddSeconds(1.0);
					}
					int num = -1;
					try
					{
						GameBridge.TryReadCurrentSelectUserRoomId(out num);
					}
					catch
					{
					}
					GameBridge.Log(string.Concat(new string[]
					{
						"save_seen src=",
						src,
						" live=",
						((P20._injectLive) ? 1 : 0).ToString(),
						" armed=",
						((P20._armed) ? 1 : 0).ToString(),
						" blocked=",
						((blocked) ? 1 : 0).ToString(),
						" slot=",
						P20._armSlot.ToString(),
						" select=",
						num.ToString(),
						" temp=",
						((TempSlot.Active) ? 1 : 0).ToString(),
						" tempSlot=",
						TempSlot.Slot.ToString()
					}));
				}
			}
			catch
			{
			}
		}

		// Token: 0x06000364 RID: 868 RVA: 0x00051BB4 File Offset: 0x0004FDB4
		private static string FileStamp(int slot)
		{
			string text2;
			try
			{
				string text = Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + slot.ToString() + ".bin");
				if (!File.Exists(text))
				{
					text2 = "missing";
				}
				else
				{
					FileInfo fileInfo = new FileInfo(text);
					string text3 = P20.ContentShaSlot(slot);
					string text4 = (string.IsNullOrEmpty(text3) ? "-" : ((text3.Length >= 8) ? text3.Substring(0, 8) : text3));
					text2 = string.Concat(new string[]
					{
						fileInfo.Length.ToString(),
						":",
						fileInfo.LastWriteTime.ToString("HH:mm:ss.fff"),
						":",
						text4
					});
				}
			}
			catch (Exception ex6)
			{
				text2 = "err:" + ex6.GetType().Name;
			}
			return text2;
		}

		// Token: 0x06000365 RID: 869 RVA: 0x00051CA4 File Offset: 0x0004FEA4
		private static string ContentShaSlot(int slot)
		{
			string text2;
			try
			{
				string text = Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + slot.ToString() + ".bin");
				byte[] array;
				string text3;
				if (!File.Exists(text))
				{
					text2 = "-";
				}
				else if (!SaveStore.TryDecrypt(File.ReadAllBytes(text), slot, out array, out text3))
				{
					text2 = "undecryptable";
				}
				else
				{
					using (SHA256 sha = SHA256.Create())
					{
						byte[] array2 = sha.ComputeHash(array);
						StringBuilder stringBuilder = new StringBuilder(array2.Length * 2);
						for (int i = 0; i < array2.Length; i++)
						{
							stringBuilder.Append(array2[i].ToString("X2"));
						}
						text2 = stringBuilder.ToString();
					}
				}
			}
			catch
			{
				text2 = "err";
			}
			return text2;
		}

		// Token: 0x06000366 RID: 870 RVA: 0x00051D84 File Offset: 0x0004FF84
		/// <summary>d183: path of the armed/origin slot file. No numeric slot ids.</summary>
		private static string ArmedSlotPath()
		{
			int slot = P20._armSlot;
			if (slot < 0) slot = P20._origSelect;
			if (slot < 0) return null;
			return Path.Combine(SaveStore.DefaultDir(), "RoomSaveDataV2_" + slot.ToString() + ".bin");
		}

		private static string ContentSha24()
		{
			string text2;
			try
			{
				string text = ArmedSlotPath();
				byte[] array;
				string text3;
				if (!File.Exists(text))
				{
					text2 = "-";
				}
				else if (!SaveStore.TryDecrypt(File.ReadAllBytes(text), P20._armSlot, out array, out text3))
				{
					text2 = "undecryptable";
				}
				else
				{
					using (SHA256 sha = SHA256.Create())
					{
						byte[] array2 = sha.ComputeHash(array);
						StringBuilder stringBuilder = new StringBuilder(array2.Length * 2);
						for (int i = 0; i < array2.Length; i++)
						{
							stringBuilder.Append(array2[i].ToString("X2"));
						}
						text2 = stringBuilder.ToString();
					}
				}
			}
			catch
			{
				text2 = "err";
			}
			return text2;
		}

		// Token: 0x04000180 RID: 384
		private static bool _armed;

		// Token: 0x04000181 RID: 385
		private static object _oldObj;

		// Token: 0x04000182 RID: 386
		private static int _oldIndex = -1;

		// Token: 0x04000183 RID: 387

		// Token: 0x04000184 RID: 388

		// Token: 0x04000185 RID: 389

		// Token: 0x04000186 RID: 390
		private static object _origWrapper;

		// Token: 0x04000187 RID: 391
		private static int _origSelect = -1;

		// Token: 0x04000188 RID: 392

		// Token: 0x04000189 RID: 393
		private static string _shaBefore = "-";

		// Token: 0x0400018A RID: 394
		private static bool _loadedLogged;


		// Token: 0x04000191 RID: 401
		private static int _irStage;

		// Token: 0x04000192 RID: 402
		private static int _irSlot = -1;

		// Token: 0x04000193 RID: 403
		private static DateTime _irStart = DateTime.MinValue;

		// Token: 0x04000194 RID: 404
		private static DateTime _irStepAt = DateTime.MinValue;

		// Token: 0x04000195 RID: 405
		private static DateTime _irLogAt = DateTime.MinValue;

		// Token: 0x04000196 RID: 406
		private static DateTime _irHomeAt = DateTime.MinValue;

		// Token: 0x04000197 RID: 407
		private static DateTime _irPushAt = DateTime.MinValue;

		// Token: 0x04000198 RID: 408
		private static bool _irRetried;

		// Token: 0x04000199 RID: 409
		private static bool _irClickRetried;

		// Token: 0x0400019A RID: 410
		private static bool _irLoaderFallback;

		// Token: 0x0400019B RID: 411
		private static int _irFromSlot = -1;

		// Token: 0x0400019C RID: 412
		private static int _irPushN;

		// Token: 0x0400019D RID: 413
		private static bool _irLoaderTried;

		// Token: 0x0400019E RID: 414
		private static int _irClickN;

		// Token: 0x0400019F RID: 415
		private static bool _irLoadingSeen;

		// Token: 0x040001A0 RID: 416
		private static bool _irUiHidden;

		// Token: 0x040001A1 RID: 417

		// Token: 0x040001A2 RID: 418
		private static bool _irHomeTried;

		// Token: 0x040001A3 RID: 419
		private static DateTime _irHpAt = DateTime.MinValue;

		// Token: 0x040001A4 RID: 420
		private static int _irHpTry;

		// Token: 0x040001A5 RID: 421
		private static DateTime _irLoadingAt = DateTime.MinValue;

		// Token: 0x040001A6 RID: 422
		private static DateTime _irClickAt = DateTime.MinValue;

		// Token: 0x040001A7 RID: 423
		private static int _irOrigSlot = -1;

		// Token: 0x040001A8 RID: 424
		private static bool _dlgSeen;

		// Token: 0x040001A9 RID: 425
		private static bool _restored;

		// Token: 0x040001AA RID: 426

		// Token: 0x040001AB RID: 427
		private static DateTime _roomAt = DateTime.MinValue;

		// Token: 0x040001AC RID: 428
		private static DateTime _nextProgressAt = DateTime.MinValue;

		// Token: 0x040001AD RID: 429
		private static int _maxPlaced;
		private static bool _injIncLogged;

		// Token: 0x040001AE RID: 430
		private static int _expectItems = -1;

		// Token: 0x040001AF RID: 431
		private static int _expectHandlers = -1;

		// Token: 0x040001B0 RID: 432
		private static int _okStableN;

		// Token: 0x040001B1 RID: 433
		private static DateTime _okStableAt = DateTime.MinValue;

		// Token: 0x040001B2 RID: 434
		private static bool _selEnterDone;

		// Token: 0x040001B3 RID: 435
		private static bool _editPushed;

		// Token: 0x040001B4 RID: 436

		// Token: 0x040001B5 RID: 437

		// Token: 0x040001B6 RID: 438

		// Token: 0x040001B7 RID: 439

		// Token: 0x040001B8 RID: 440

		// Token: 0x040001B9 RID: 441

		// Token: 0x040001BA RID: 442

		// Token: 0x040001BB RID: 443

		// Token: 0x040001BC RID: 444

		// Token: 0x040001BD RID: 445

		// Token: 0x040001BE RID: 446

		// Token: 0x040001BF RID: 447

		// Token: 0x040001C0 RID: 448

		// Token: 0x040001C1 RID: 449

		// Token: 0x040001C2 RID: 450

		// Token: 0x040001C3 RID: 451

		// Token: 0x040001C4 RID: 452

		// Token: 0x040001C5 RID: 453

		// Token: 0x040001C6 RID: 454

		// Token: 0x040001C7 RID: 455
		private static bool _tempMode;

		// Token: 0x040001C8 RID: 456
		private static bool _tempLeavePending;

		// Token: 0x040001C9 RID: 457
		private static int _tempGoneFrames;

		// Token: 0x040001CA RID: 458
		private static bool _tempRoomSeen;

		// Token: 0x040001CB RID: 459
		private static int _tempAbortGoneFrames;

		// Token: 0x040001CC RID: 460
		private static DateTime _tempCreateAt = DateTime.MinValue;

		// Token: 0x040001CD RID: 461
		private static bool _tempListMissingLogged;

		// Token: 0x040001CE RID: 462
		private static bool _tempWrongLogged;

		// Token: 0x040001CF RID: 463
		private static string _tempRoute;

		// Token: 0x040001D0 RID: 464
		private static string _tempPhase = "none";

		// Token: 0x040001D1 RID: 465

		// Token: 0x040001D2 RID: 466

		// Token: 0x040001D3 RID: 467
		private static DateTime _tempUnloadAt = DateTime.MinValue;

		// Token: 0x040001D4 RID: 468
		private static DateTime _autoListAt = DateTime.MinValue;

		// Token: 0x040001D5 RID: 469
		private static bool _autoListClicked;

		// Token: 0x040001D6 RID: 470

		// Token: 0x040001D7 RID: 471

		// Token: 0x040001D8 RID: 472

		// Token: 0x040001D9 RID: 473

		// Token: 0x040001DA RID: 474

		// Token: 0x040001DB RID: 475

		// Token: 0x040001DC RID: 476

		// Token: 0x040001DD RID: 477

		// Token: 0x040001DE RID: 478
		private static bool _entered;

		// Token: 0x040001DF RID: 479

		// Token: 0x040001E0 RID: 480

		// Token: 0x040001E1 RID: 481

		// Token: 0x040001E2 RID: 482

		// Token: 0x040001E3 RID: 483

		// Token: 0x040001E4 RID: 484

		// Token: 0x040001E5 RID: 485

		// Token: 0x040001E6 RID: 486

		// Token: 0x040001E7 RID: 487

		// Token: 0x040001E8 RID: 488

		// Token: 0x040001E9 RID: 489

		// Token: 0x040001EA RID: 490
		private static DateTime _uiProbeAt = DateTime.MinValue;

		// Token: 0x040001EB RID: 491
		private static int _uiProbeN;

		// Token: 0x040001EC RID: 492

		// Token: 0x040001ED RID: 493

		// Token: 0x040001EE RID: 494
		private static bool _uv2Active;

		// Token: 0x040001EF RID: 495
		private static string _uv2Why;

		// Token: 0x040001F0 RID: 496
		private static DateTime _uv2Until = DateTime.MinValue;

		// Token: 0x040001F1 RID: 497
		private static DateTime _uv2LogAt = DateTime.MinValue;

		// Token: 0x040001F2 RID: 498
		private static int _enterRetryN;

		// Token: 0x040001F3 RID: 499
		private static DateTime _abortDeadline = DateTime.MinValue;

		// Token: 0x040001F4 RID: 500
		private static bool _abortArmed;

		// Token: 0x040001F5 RID: 501
		private static int _reloadN;

		// Token: 0x040001F6 RID: 502
		private static DateTime _unlockDeadline = DateTime.MinValue;

		// Token: 0x040001F7 RID: 503
		private static int _savedSelect = -1;

		// Token: 0x040001F8 RID: 504
		private static DateTime _eaGoodAt = DateTime.MinValue;

		// Token: 0x040001F9 RID: 505

		// Token: 0x040001FA RID: 506
		private static int _eaTries;

		// Token: 0x040001FB RID: 507
		private static bool _eaOkLogged;

		// Token: 0x040001FC RID: 508
		private static string _eaSrc = "-";

		// Token: 0x040001FD RID: 509
		private static bool _eaStartedForRoom;

		// Token: 0x040001FE RID: 510
		private static DateTime _eaDwellAt = DateTime.MinValue;

		// Token: 0x040001FF RID: 511
		private static bool _eaReadyLogged;

		// Token: 0x04000200 RID: 512
		private static DateTime _gateLogAt = DateTime.MinValue;

		// Token: 0x04000201 RID: 513
		private static DateTime _ewLogAt = DateTime.MinValue;

		// Token: 0x04000202 RID: 514
		private static int _eaPushCount;

		// Token: 0x04000203 RID: 515
		private static bool _eaStopped;

		// Token: 0x04000204 RID: 516
		private static bool _eaFailLogged;

		// Token: 0x04000205 RID: 517
		private static DateTime _eaStart = DateTime.MinValue;

		// Token: 0x04000206 RID: 518
		private static DateTime _enterConfirmAt = DateTime.MinValue;

		// Token: 0x04000207 RID: 519
		private static DateTime _enterStartAt = DateTime.MinValue;

		// Token: 0x04000208 RID: 520
		private static int _enterTries;

		// Token: 0x04000209 RID: 521
		private static int _enterH0;

		// Token: 0x0400020A RID: 522
		private static DateTime _enterHoldLogAt = DateTime.MinValue;

		// Token: 0x0400020B RID: 523
		private static DateTime _enterWaitLogAt = DateTime.MinValue;

		// Token: 0x0400020C RID: 524
		private static DateTime _stallSkipLogAt = DateTime.MinValue;

		// Token: 0x0400020D RID: 525
		private static bool _exitSceneGoneLogged;

		// Token: 0x0400020E RID: 526
		private static DateTime _exitPreSince = DateTime.MinValue;

		// Token: 0x0400020F RID: 527

		// Token: 0x04000210 RID: 528

		// Token: 0x04000211 RID: 529
		private static bool _assemblyRetryDone;

		// Token: 0x04000212 RID: 530
		public static bool PushLocked;

		// Token: 0x04000213 RID: 531
		private static int _exitH = int.MinValue;

		// Token: 0x04000214 RID: 532
		private static DateTime _exitHAt = DateTime.MinValue;

		// Token: 0x04000215 RID: 533
		private static int _exitHChanges;

		// Token: 0x04000216 RID: 534
		private static bool _eaGateLogged;

		// Token: 0x04000217 RID: 535

		// Token: 0x04000218 RID: 536
		private static bool _eaStartLogged;

		// Token: 0x04000219 RID: 537


		// Token: 0x0400021A RID: 538
		private static DateTime _eaPushAt = DateTime.MinValue;

		// Token: 0x0400021B RID: 539
		private static DateTime _eaStageAt = DateTime.MinValue;

		// Token: 0x0400021C RID: 540
		private static int _eaStage;

		// Token: 0x0400021D RID: 541
		private static bool _eaRelaxLogged;

		// Token: 0x0400021E RID: 542
		private static bool _eaDrainLogged;

		// Token: 0x0400021F RID: 543
		private static bool _probeAutoDone;

		// Token: 0x04000220 RID: 544
		private static string _abortWhy;

		// Token: 0x04000221 RID: 545
		private static int _lateN;

		// Token: 0x04000222 RID: 546
		private static int _exitPushN;

		// Token: 0x04000223 RID: 547
		private static DateTime _exitPushAt = DateTime.MinValue;

		// Token: 0x04000224 RID: 548
		private static byte[] _pendingArmData;

		// Token: 0x04000225 RID: 549
		private static int _pendingSlot = -1;

		// Token: 0x04000226 RID: 550
		private static int _pendingRoomId = -1;

		// Token: 0x04000227 RID: 551
		private static string _pendingSrcHint;

		// Token: 0x04000228 RID: 552
		private static int _pendingDecryptSlot = -1;

		// Token: 0x04000229 RID: 553
		private static string _pendingKey;

		// Token: 0x0400022A RID: 554
		private static bool _pendingIsFile;

		// Token: 0x0400022B RID: 555
		private static bool _pendingHas;

		// Token: 0x0400022C RID: 556
		private static bool _v2Active;

		// Token: 0x0400022D RID: 557
		private static DateTime _v2Until = DateTime.MinValue;

		// Token: 0x0400022E RID: 558
		private static DateTime _v2Started = DateTime.MinValue;

		// Token: 0x0400022F RID: 559
		private static bool _v2Unloaded;

		// Token: 0x04000230 RID: 560
		private static DateTime _v2StopAt = DateTime.MinValue;

		// Token: 0x04000231 RID: 561
		private static bool _v3Active;

		// Token: 0x04000232 RID: 562
		private static DateTime _v3Until = DateTime.MinValue;

		// Token: 0x04000233 RID: 563
		private static DateTime _reloadStart = DateTime.MinValue;


		// Token: 0x04000248 RID: 584

		// Token: 0x04000249 RID: 585
		private static bool _tempHandlerUnloadTried;

		// Token: 0x0400024A RID: 586
		private static bool _uiForceHidden;

		// Token: 0x0400024B RID: 587

		// Token: 0x0400024C RID: 588
		private static bool _exitDone;

		// Token: 0x0400024D RID: 589
		private static string _p221Stage = "none";

		// Token: 0x0400024E RID: 590
		private static DateTime _p221At = DateTime.MinValue;

		// Token: 0x0400024F RID: 591
		private static bool _p221EnterSide = true;

		// Token: 0x04000250 RID: 592
		private static bool _p221Fail;

		// Token: 0x04000251 RID: 593
		private static Action _p221RetryOverride;

		// Token: 0x04000252 RID: 594
		private static int _armSlot = -1;

		// Token: 0x04000253 RID: 595
		private static int _armRoomId = -1;

		// Token: 0x04000254 RID: 596
		private static bool _armNoSelect;

		// Token: 0x04000255 RID: 597
		private static bool _armFromMemory;

		// Token: 0x04000256 RID: 598
		private static DateTime _p222HoldAt = DateTime.MinValue;

		// Token: 0x04000257 RID: 599
		private static DateTime _p222HeldAt = DateTime.MinValue;

		// Token: 0x04000258 RID: 600
		private static bool _roomSeen;

		// Token: 0x04000259 RID: 601
		private static bool _editSeen;

		// Token: 0x0400025A RID: 602
		private static string _guestName;

		// Token: 0x0400025B RID: 603
		private static int _lastPlaced = -1;

		// Token: 0x0400025C RID: 604

		// Token: 0x0400025D RID: 605

		// Token: 0x0400025E RID: 606
		private static DateTime _roomStableAt = DateTime.MinValue;

		// Token: 0x0400025F RID: 607
		private static P20.Flow _flow;

		// Token: 0x04000260 RID: 608
		private static DateTime _flowAt = DateTime.MinValue;

		// Token: 0x04000261 RID: 609
		private static DateTime _flowDeadline = DateTime.MinValue;

		// Token: 0x04000262 RID: 610
		private static DateTime _flowNext = DateTime.MinValue;

		// Token: 0x04000263 RID: 611
		private static int _flowTries;

		// Token: 0x04000264 RID: 612

		// Token: 0x04000265 RID: 613

		// Token: 0x04000266 RID: 614
		private static bool _titleFallback;

		// Token: 0x04000267 RID: 615
		private static object _lastUrd;

		// Token: 0x04000268 RID: 616
		private static DateTime _armedAt = DateTime.MinValue;

		// Token: 0x04000269 RID: 617
		private static bool _watchdogFired;

		// Token: 0x0400026A RID: 618

		// Token: 0x0400026B RID: 619

		// Token: 0x0400026C RID: 620

		// Token: 0x0400026D RID: 621

		// Token: 0x0400026E RID: 622
		private static int _editGoneFrames;

		// Token: 0x0400026F RID: 623
		private static bool _dlgPrev;

		// Token: 0x04000270 RID: 624

		// Token: 0x04000271 RID: 625
		private static readonly string[] SaveFieldNames = new string[] { "UserRoomId", "UserRoomDataWrapper", "RoomStateDataList", "MultiUserRoomId", "OfficialMultiRoomTagIds", "CustomTags", "MultiRoomHostSettings" };

		// Token: 0x04000272 RID: 626
		private static Dictionary<string, object> _origFields;

		// Token: 0x04000273 RID: 627
		private static bool _swapDiagLogged;

		// Token: 0x04000274 RID: 628
		private static bool _panelClosed;

		// Token: 0x04000275 RID: 629
		private static bool _moveNoop;

		// Token: 0x04000276 RID: 630
		private static bool _unloadTried;

		// Token: 0x04000277 RID: 631
		private static bool _unloadFallback;

		// Token: 0x04000278 RID: 632
		private static DateTime _unloadAt = DateTime.MinValue;

		// Token: 0x04000279 RID: 633
		private static DateTime _unloadLogAt = DateTime.MinValue;

		// Token: 0x0400027A RID: 634
		private static bool _restorePending;

		// Token: 0x0400027B RID: 635
		private static string _restoreWhy = "-";

		// Token: 0x0400027C RID: 636
		private static bool _restoreKeep;

		// Token: 0x0400027D RID: 637
		private static bool _restoreBypass;

		// Token: 0x0400027E RID: 638
		private static DateTime _restorePendingAt = DateTime.MinValue;

		// Token: 0x0400027F RID: 639

		// Token: 0x04000280 RID: 640
		private static int _placedPrev = -1;

		// Token: 0x04000281 RID: 641
		private static DateTime _overlapLogAt = DateTime.MinValue;

		// Token: 0x04000282 RID: 642
		private static bool _handlersLogDone;

		// Token: 0x04000283 RID: 643
		private static DateTime _readyForceAt = DateTime.MinValue;

		// Token: 0x04000284 RID: 644

		// Token: 0x04000285 RID: 645

		// Token: 0x04000286 RID: 646
		private static bool _idsLogged;

		// Token: 0x04000287 RID: 647
		private static DateTime _stallSince = DateTime.MinValue;

		// Token: 0x04000288 RID: 648
		private static int _stallHandlers = -1;

		// Token: 0x04000289 RID: 649
		private static DateTime _stallLoadSince = DateTime.MinValue;

		// Token: 0x0400028A RID: 650
		private static DateTime _noHandlerSince = DateTime.MinValue;

		// Token: 0x0400028B RID: 651
		private static string _stallKind;

		// Token: 0x0400028C RID: 652
		private static bool _injectLive;

		// Token: 0x0400028D RID: 653
		private static object _origCur;

		// Token: 0x0400028E RID: 654
		private static int _origCurItems = -1;

		// Token: 0x0400028F RID: 655
		private static bool _urdPending;

		// Token: 0x04000290 RID: 656
		private static bool _urdRestored;

		// Token: 0x04000291 RID: 657
		private static bool _repoRestored;

		// Token: 0x04000292 RID: 658
		private static int _urdExpect = -1;

		// Token: 0x04000293 RID: 659
		private static bool _urdReloadPushed;

		// Token: 0x04000294 RID: 660
		private static DateTime _urdVerifyAt = DateTime.MinValue;

		// Token: 0x04000295 RID: 661

		// Token: 0x04000296 RID: 662
		private static DateTime _reloadUntil = DateTime.MinValue;

		// Token: 0x04000297 RID: 663
		private static DateTime _lockBannerAt = DateTime.MinValue;

		// Token: 0x04000298 RID: 664
		private static int _lockBannerN;

		// Token: 0x04000299 RID: 665
		private static bool _subDeleteDone;

		// Token: 0x0400029A RID: 666
		private static int _subDeleteTry;

		// Token: 0x0400029B RID: 667
		private static DateTime _subDeleteAt = DateTime.MinValue;

		// Token: 0x0400029C RID: 668
		private static int _oldCount = -1;

		// Token: 0x0400029D RID: 669
		private static int _urdTries;

		// Token: 0x0400029E RID: 670
		private static bool _urdHold;

		// Token: 0x0400029F RID: 671
		private static DateTime _urdTryAt = DateTime.MinValue;

		// Token: 0x040002A0 RID: 672
		private static bool _urdNoTargetLogged;

		// Token: 0x040002A1 RID: 673

		// Token: 0x040002A2 RID: 674
		private static DateTime _unblockAt = DateTime.MinValue;

		// Token: 0x040002A3 RID: 675
		private static DateTime _unblockLogAt = DateTime.MinValue;

		// Token: 0x040002A4 RID: 676
		private static DateTime _seenSaverAt = DateTime.MinValue;

		// Token: 0x040002A5 RID: 677
		private static DateTime _seenRequestAt = DateTime.MinValue;

		// Token: 0x040002A6 RID: 678
		private static DateTime _seenRepoAt = DateTime.MinValue;

		// Token: 0x040002A7 RID: 679
		private static DateTime _failSuppressAt = DateTime.MinValue;

		// Token: 0x040002A8 RID: 680
		private static bool _stallShown;

		// Token: 0x040002A9 RID: 681
		private static int _stallCount;

		// Token: 0x040002AA RID: 682
		private static bool _browseOnly;

		// Token: 0x040002AB RID: 683
		private static bool _directMissing;

		// Token: 0x040002AC RID: 684

		// Token: 0x040002AD RID: 685
		private static DateTime _slowSince = DateTime.MinValue;

		// Token: 0x040002AE RID: 686
		private static int _slowPlaced = -1;

		// Token: 0x040002AF RID: 687
		private static DateTime _roomSeenAt = DateTime.MinValue;

		// Token: 0x040002B0 RID: 688
		private static DateTime _placedChangeAt = DateTime.MinValue;

		// Token: 0x040002B1 RID: 689
		private static DateTime _handlersChangeAt = DateTime.MinValue;

		// Token: 0x040002B2 RID: 690
		private static bool _slowBannerShown;

		// Token: 0x040002B3 RID: 691
		private static bool _leaving;

		// Token: 0x040002B4 RID: 692

		// Token: 0x040002B5 RID: 693

		// Token: 0x040002B6 RID: 694
		private static DateTime _loadIgnoreSince = DateTime.MinValue;

		// Token: 0x040002B7 RID: 695
		private static bool _loadIgnored;

		// Token: 0x040002B8 RID: 696
		private static bool _lastReady;

		// Token: 0x040002B9 RID: 697

		// Token: 0x040002BA RID: 698

		// Token: 0x040002BB RID: 699

		// Token: 0x040002BC RID: 700

		// Token: 0x040002BD RID: 701

		// Token: 0x040002BE RID: 702

		// Token: 0x040002BF RID: 703

		// Token: 0x040002C0 RID: 704

		// Token: 0x040002C1 RID: 705
		private static DateTime _uiCloseAt = DateTime.MinValue;

		// Token: 0x040002C2 RID: 706

		// Token: 0x040002C3 RID: 707
		private static int _uiCloseN;

		// Token: 0x040002C4 RID: 708

		// Token: 0x040002C5 RID: 709
		private static bool _uiCloseChecked;

		// Token: 0x040002C6 RID: 710
		private static bool _uiExtraSeen;

		// Token: 0x040002C7 RID: 711
		private static DateTime _leaveStartedAt = DateTime.MinValue;

		// Token: 0x040002C8 RID: 712
		private static DateTime _leaveNextAt = DateTime.MinValue;

		// Token: 0x040002C9 RID: 713
		private static DateTime _leaveLogAt = DateTime.MinValue;

		// Token: 0x040002CA RID: 714
		private static int _leaveTries;

		// Token: 0x040002CB RID: 715
		private static bool _leavePendingCheck;

		// Token: 0x040002CC RID: 716
		private static int _leaveH0;

		// Token: 0x040002CD RID: 717
		private static string _leaveS0;

		// Token: 0x040002CE RID: 718
		private static int _leaveNoop;

		// Token: 0x040002CF RID: 719
		private static bool _leaveUnloaded;

		// Token: 0x040002D0 RID: 720
		private static DateTime _leaveUnloadAt = DateTime.MinValue;

		// Token: 0x040002D1 RID: 721
		private static bool _leaveBlack;

		// Token: 0x040002D2 RID: 722
		private static bool _leaveResetSent;

		// Token: 0x040002D3 RID: 723

		// Token: 0x040002D4 RID: 724

		// Token: 0x040002D5 RID: 725
		private static readonly bool PreinjectOn = true;


		// Token: 0x02000034 RID: 52
		private enum Flow
		{
			// Token: 0x04000462 RID: 1122
			None,
			// Token: 0x04000463 RID: 1123
			MoveToTitleWait,
			// Token: 0x04000464 RID: 1124
			TitleNextPush,
			// Token: 0x04000465 RID: 1125
			HomeArm,
			// Token: 0x04000466 RID: 1126
			MoveToRoomPush,
			// Token: 0x04000467 RID: 1127
			EditPush,
			// Token: 0x04000468 RID: 1128
			ExitTitleWait,
			// Token: 0x04000469 RID: 1129
			ExitTitleNext,
			// Token: 0x0400046A RID: 1130
			ExitHomeWait,
			// Token: 0x0400046B RID: 1131
			ExitOwnRoom
		}
	}
}
