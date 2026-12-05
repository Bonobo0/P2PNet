using UnityEngine.Scripting;

// 다른 어셈블리가 이 어셈블리의 타입을 직접 참조하지 않습니다(RuntimeInitializeOnLoadMethod로 자신을 등록).
// 코드 스트리핑이 어셈블리째 지우지 않게 합니다.
[assembly: AlwaysLinkAssembly]
