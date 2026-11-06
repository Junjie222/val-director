namespace ValorantMvm;

// The ordering belongs to the editor, even while a value field owns keyboard focus. Individual model histories own their payloads.
sealed class EditorHistoryOrder(int limit=400)
{
 internal readonly List<int> Undo=[],Redo=[];
 (int[] Undo,int[] Redo)? before;
 internal void Record(int source){before=([..Undo],[..Redo]);Undo.Add(source);if(Undo.Count>limit)Undo.RemoveAt(0);Redo.Clear();}
 internal void Withdraw(){if(before is not { } b)return;before=null;Undo.Clear();Undo.AddRange(b.Undo);Redo.Clear();Redo.AddRange(b.Redo);}
 internal int? TakeUndo(Func<int,bool> available){while(Undo.Count>0&&!available(Undo[^1]))Undo.RemoveAt(Undo.Count-1);if(Undo.Count==0)return null;var source=Undo[^1];Undo.RemoveAt(Undo.Count-1);Redo.Add(source);return source;}
 internal int? TakeRedo(Func<int,bool> available){while(Redo.Count>0&&!available(Redo[^1]))Redo.RemoveAt(Redo.Count-1);if(Redo.Count==0)return null;var source=Redo[^1];Redo.RemoveAt(Redo.Count-1);Undo.Add(source);return source;}
 internal void Clear(){Undo.Clear();Redo.Clear();before=null;}
}
